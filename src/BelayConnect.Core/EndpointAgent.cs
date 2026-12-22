using System.Security.Cryptography;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

public interface ITunnel
{
    void Up(TunnelConfiguration configuration);
    void Down();
    bool Connected { get; }
}

/// <summary>The HTTPS listener commands arrive on. Bound to the tunnel address only.</summary>
public interface ICommandListener
{
    Task StartAsync(TunnelConfiguration tunnel, DeviceSecrets secrets, CancellationToken ct);
    Task StopAsync();
}

public static class AgentStates
{
    public const string NotEnrolled = "not_enrolled";
    public const string Enrolling = "enrolling";
    public const string On = "on";
    public const string Suspended = "suspended";
    public const string Stopped = "stopped";
    public const string Revoked = "revoked";
    public const string Broken = "broken";
}

/// <summary>
/// The endpoint's whole life, on the service side. Everything that can end Belay's access ends it here in one place
/// (<see cref="HaltAsync"/>); only a person at this computer can turn it back on after a local Stop.
/// </summary>
public sealed class EndpointAgent(
    ISecretStore store, BackendClient backend, ITunnel tunnel, ICommandListener listener, IDesktopChannel desktop,
    TrustedClock clock, TimeProvider time, UpdateVerifier updates, string receiptPath, string version) : IAsyncDisposable
{
    private const string SecretsKey = "device-secrets";
    private const string PendingKey = "device-secrets-pending";
    private const string EnrollmentKey = "enrollment";
    private const string StoppedKey = "stopped-here";
    private const string ConsentKey = "consent";
    private const string BlocksKey = "blocked-here";
    public const int ConsentVersion = 1;

    private readonly SemaphoreSlim _life = new(1, 1);
    private readonly SemaphoreSlim _sync = new(1, 1);
    private DeviceSecrets? _secrets;
    private DeviceSecrets? _pending;
    private Enrollment? _enrollment;
    private ReceiptLog? _receipts;
    private CommandProcessor? _processor;
    private CancellationTokenSource? _enrolling;
    private volatile EndpointPolicy? _policy;
    private volatile IReadOnlyList<Block> _blocks = [];
    private volatile bool _up;
    private volatile bool _locked;
    private volatile string _state = AgentStates.NotEnrolled;
    private EnrollmentView? _view;
    private string? _problem;
    private UpdateManifest? _update;
    private int _disposed;

    public LeaseBook Leases { get; } = new(store);
    public string State => _state;
    public ReceiptLog? Receipts => _receipts;
    public UpdateManifest? Update => _update;
    public string? EndpointId => _enrollment?.EndpointId;

    public AgentStatus Status()
    {
        var lease = Leases.Current;
        var policy = _policy;
        return new AgentStatus(
            _state, _up && tunnel.Connected, _enrollment?.OrganizationName, store.Read(ConsentKey) is not null, lease?.Purpose,
            lease is null ? [] : [.. lease.Scopes.Order()], policy is null ? [] : [.. policy.Apps.Where(app => !Blocks.HasProgram(Blocks.With(policy, _blocks)!, app.ExecutableName)).Select(app => app.DisplayName)],
            Leases.Hold switch { HoldReason.HumanTakeover => "you_took_over", HoldReason.PausedHere => "paused",
                HoldReason.UsedFromBelay => "used_from_belay", _ => "" },
            Leases.CheckNeeded, _view, _problem, _update?.Version, Leases.PersonName,
            [.. (policy?.Apps ?? []).Select(app => new ProgramName(app.DisplayName, app.ExecutableName))], _blocks, policy?.Blocked ?? []);
    }

    /// <summary>What the desktop app needs to run the controller, and whether it may run at all right now.</summary>
    public DesktopConfiguration DesktopSettings() =>
        new(_enrollment?.Tunnel.Address ?? "", 0, _up && !_locked && _state == AgentStates.On);

    /// <summary>At boot, before anybody signs in. The tunnel comes up; nothing can be done on a desktop until there is one.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        await _life.WaitAsync(ct);
        try
        {
            try
            {
                if (store.Read(BlocksKey) is { } blocks) _blocks = Wire.Decode<BlockList>(blocks).Blocks;
            }
            catch (ProtocolException)
            {
                // What must be left alone is not known, so nothing is used.
                _state = AgentStates.Broken;
                return;
            }
            if (store.Read(EnrollmentKey) is not { } enrollment || store.Read(SecretsKey) is not { } secrets) return;
            _secrets = Wire.Decode<DeviceSecrets>(secrets);
            _pending = store.Read(PendingKey) is { } pending ? Wire.Decode<DeviceSecrets>(pending) : null;
            _enrollment = Wire.Decode<Enrollment>(enrollment);
            try
            {
                Assemble();
            }
            catch (ProtocolException)
            {
                // An edited receipt file. Belay is not reachable until an administrator enrolls this computer again.
                _state = AgentStates.Broken;
                return;
            }
            _state = store.Read(StoppedKey) is null ? AgentStates.On : AgentStates.Stopped;
            if (Leases.Uncertain) Record("restart", "check_needed");
        }
        finally
        {
            _life.Release();
        }
        if (_state == AgentStates.On) await UpAsync(ct);
    }

    private void Assemble()
    {
        var enrollment = _enrollment!;
        _receipts = new ReceiptLog(store, receiptPath, enrollment.EndpointId, enrollment.OrganizationId, () => _secrets!.Signing());
        _processor?.Dispose();
        _processor = new CommandProcessor(
            new EndpointIdentity(enrollment.EndpointId, enrollment.OrganizationId), clock, Leases, _receipts, store, desktop,
            () => Keys("command"), () => Keys("approval"), () => Blocks.With(_policy, _blocks), () => _secrets!.Signing());
    }

    private Dictionary<string, byte[]> Keys(string use) =>
        _enrollment!.Keys.Where(key => key.Uses.Contains(use)).ToDictionary(key => key.KeyId, key => Wire.UnB64(key.PublicKey));

    private async Task UpAsync(CancellationToken ct)
    {
        await _life.WaitAsync(ct);
        try
        {
            if (_up || _state != AgentStates.On || store.Read(ConsentKey) is null) return;
            var configuration = TunnelConfiguration.From(_enrollment!.Tunnel, _secrets!.TunnelPrivateKey);
            tunnel.Up(configuration);
            try
            {
                await listener.StartAsync(configuration, _secrets, ct);
            }
            catch
            {
                tunnel.Down();
                throw;
            }
            _up = true;
        }
        finally
        {
            _life.Release();
        }
    }

    // ------------------------------------------------------------------------------------------------ commands

    public Task<SignedEnvelope> CommandAsync(SignedEnvelope envelope, CancellationToken ct) =>
        _state == AgentStates.On && !_locked && _processor is { } processor
            ? processor.ProcessAsync(envelope, ct)
            : throw new ProtocolException(_locked ? "session_locked" : "endpoint_off");

    // ------------------------------------------------------------------------------------------------ enrollment

    /// <summary>Asked for by the person at the computer. A second ask replaces the first one's code.</summary>
    public async Task<EnrollmentView> EnrollAsync(string machineLabel, CancellationToken ct)
    {
        if (_state is not (AgentStates.NotEnrolled or AgentStates.Enrolling or AgentStates.Revoked or AgentStates.Broken))
            throw new ProtocolException("already_enrolled");
        if (store.Read(ConsentKey) is null) throw new ProtocolException("consent_needed");
        if (_enrolling is { } old) await old.CancelAsync();
        var secrets = DeviceSecrets.Create();
        var key = secrets.Signing();
        var authorization = await backend.AuthorizeAsync(key.Sign(Domains.Enrollment, new EnrollmentBody(
            1, BackendClient.ClientId, Wire.B64(key.PublicKey), secrets.TunnelPublicKey(), secrets.TlsCertificateText(),
            machineLabel.Trim() is { Length: > 0 } label ? label[..Math.Min(label.Length, 60)] : "Workstation", version,
            time.GetUtcNow().ToUnixTimeMilliseconds(), Nonce())), ct);
        _view = new EnrollmentView(
            authorization.UserCode,
            Digests.VerificationCode(
                Wire.B64(key.PublicKey), secrets.TunnelPublicKey(), secrets.TlsCertificateText(), authorization.Challenge),
            authorization.VerificationUriComplete, authorization.ExpiresIn);
        _problem = null;
        _state = AgentStates.Enrolling;
        _enrolling = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(authorization.ExpiresIn, 30, 1800)));
        _ = PollAsync(secrets, authorization, _enrolling);
        return _view;
    }

    private async Task PollAsync(DeviceSecrets secrets, DeviceAuthorization authorization, CancellationTokenSource stop)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(authorization.Interval, 1, 60));
        var proof = secrets.Signing().Sign(Domains.Enrollment, new EnrollmentProof(
            1, Digests.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(authorization.DeviceCode)), authorization.Challenge,
            time.GetUtcNow().ToUnixTimeMilliseconds()));
        var problem = "expired";
        try
        {
            while (true)
            {
                await Task.Delay(interval, time, stop.Token);
                try
                {
                    var (result, enrollment) = await backend.PollAsync(authorization.DeviceCode, proof, stop.Token);
                    if (result == PollResult.Pending) continue;
                    if (result == PollResult.SlowDown)
                    {
                        interval += TimeSpan.FromSeconds(5);
                        continue;
                    }
                    if (result == PollResult.Enrolled)
                    {
                        await KeepAsync(secrets, enrollment!, stop.Token);
                        await FirstSyncAsync(stop.Token);
                        return;
                    }
                    problem = result == PollResult.Denied ? "denied" : "expired";
                    break;
                }
                catch (HttpRequestException)
                {
                    interval = TimeSpan.FromSeconds(Math.Min(interval.TotalSeconds * 2, 60));
                }
            }
        }
        catch (OperationCanceledException) when (_enrolling != stop)
        {
            return; // Replaced by a newer code, whose state this must not touch.
        }
        catch (OperationCanceledException)
        {
        }
        catch (ProtocolException e)
        {
            problem = e.Code;
        }
        (_view, _problem, _state) = (null, problem, AgentStates.NotEnrolled);
    }

    private async Task KeepAsync(DeviceSecrets secrets, Enrollment enrollment, CancellationToken ct)
    {
        TunnelConfiguration.From(enrollment.Tunnel, secrets.TunnelPrivateKey);
        if (enrollment.V != 1 || !enrollment.Keys.Any(key => key.Uses.Contains("command"))
            || !enrollment.Keys.Any(key => key.Uses.Contains("desired")))
            throw new ProtocolException("enrollment_invalid");
        await _life.WaitAsync(ct);
        try
        {
            // A new endpoint starts a new record; the old one is kept beside it.
            if (File.Exists(receiptPath)) File.Move(receiptPath, $"{receiptPath}.{time.GetUtcNow():yyyyMMddHHmmss}");
            store.Delete("receipt-head");
            store.Delete("lease-high-water");
            store.Delete(PendingKey);
            store.Delete(StoppedKey);
            store.Write(SecretsKey, Wire.Encode(secrets));
            store.Write(EnrollmentKey, Wire.Encode(enrollment));
            (_secrets, _pending, _enrollment, _policy) = (secrets, null, enrollment, null);
            Assemble();
            _receipts!.Append("enrolled", "ok", time.GetUtcNow().ToUnixTimeMilliseconds());
            (_view, _problem, _state) = (null, null, AgentStates.On);
        }
        finally
        {
            _life.Release();
        }
    }

    /// <summary>The computer is connected whether or not this works: the code is spent, and the service keeps trying.</summary>
    private async Task FirstSyncAsync(CancellationToken ct)
    {
        try
        {
            await SyncAsync(ct);
            await UpAsync(ct);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
    }

    // ------------------------------------------------------------------------------------------------ sync

    /// <summary>One signed exchange with Belay: health and receipts out; status, policy, rotation and the time in.</summary>
    public async Task SyncAsync(CancellationToken ct)
    {
        // One at a time: two answers applied in the wrong order could undo a change of keys or status.
        await _sync.WaitAsync(ct);
        try
        {
            await ExchangeAsync(ct);
        }
        finally
        {
            _sync.Release();
        }
    }

    private async Task ExchangeAsync(CancellationToken ct)
    {
        if (_enrollment is not { } enrollment || _secrets is not { } secrets || _receipts is not { } receipts
            || _state is AgentStates.Revoked or AgentStates.Broken) return;
        var nonce = Nonce();
        var asked = clock.Mark();
        var request = new SyncRequest(
            1, enrollment.EndpointId, nonce, time.GetUtcNow().ToUnixTimeMilliseconds(), version, _state, _policy?.Version ?? 0,
            receipts.Seq, receipts.Hash, receipts.Unsent(), _pending is { } next ? Rotation(next, enrollment.EndpointId, nonce) : null);
        var answer = await backend.SyncAsync(secrets.Signing().Sign(Domains.DeviceRequest, request), ct);
        if (answer is null && _pending is { } pending)
        {
            // Belay took the new keys but its answer was lost. The new key is then the one it knows.
            answer = await backend.SyncAsync(pending.Signing().Sign(Domains.DeviceRequest, request with { Rotation = null }), ct);
            if (answer is not null) await AdoptAsync(pending, ct);
        }
        if (answer is null)
        {
            await HaltAsync(AgentStates.Revoked, "key_unknown");
            return;
        }
        var desired = Envelopes.Open<DesiredState>(Domains.Desired, answer, Keys("desired"));
        if (desired.V != 1 || desired.EndpointId != enrollment.EndpointId || desired.Nonce != nonce)
            throw new ProtocolException("answer_mismatch");
        clock.Set(desired.ServerTime, asked);
        receipts.Kept(desired.ReceiptsKept);
        if (desired.RotationAccepted && _pending is { } accepted) await AdoptAsync(accepted, ct);
        // An older policy is a replay or a mistake; neither may widen what is allowed here.
        if (desired.Policy is { } policy && policy.Version >= (_policy?.Version ?? 0)) _policy = policy;
        switch (desired.Status)
        {
            case "revoked":
                await HaltAsync(AgentStates.Revoked, "revoked");
                return;
            case "suspended" when _state == AgentStates.On:
                await HaltAsync(AgentStates.Suspended, "suspended");
                break;
            case "active" when _state == AgentStates.Suspended:
                _state = AgentStates.On;
                Record("resumed", "by_administrator");
                break;
        }
        if (desired.RotateKeys && _pending is null)
        {
            var fresh = DeviceSecrets.Create();
            store.Write(PendingKey, Wire.Encode(fresh));
            _pending = fresh;
        }
        if (desired.Update is { } offer && clock.TryNow(out var now))
        {
            try
            {
                _update = updates.Check(offer, now);
            }
            catch (ProtocolException)
            {
                _update = null;
            }
        }
        if (_state == AgentStates.On) await UpAsync(ct);
    }

    private static RotationRequest Rotation(DeviceSecrets next, string endpointId, string nonce)
    {
        var key = next.Signing();
        return new RotationRequest(
            Wire.B64(key.PublicKey), next.TunnelPublicKey(), next.TlsCertificateText(),
            key.Sign(Domains.DeviceRequest, new RotationProof(1, endpointId, nonce)));
    }

    private async Task AdoptAsync(DeviceSecrets next, CancellationToken ct)
    {
        await TakeDownAsync("keys_changed", ct);
        store.Write(SecretsKey, Wire.Encode(next));
        store.Delete(PendingKey);
        (_secrets, _pending) = (next, null);
        Record("keys_changed", "ok");
    }

    // ------------------------------------------------------------------------------------------------ ending access

    /// <summary>Stops the desktop first, without waiting for anything; the tunnel and the record follow.</summary>
    private async Task HaltAsync(string state, string code)
    {
        desktop.Suspend(code);
        Leases.End();
        _state = state;
        await TakeDownAsync(code, CancellationToken.None);
        Record(state, code);
        if (state != AgentStates.Revoked) return;
        store.Delete(SecretsKey);
        store.Delete(PendingKey);
        store.Delete(EnrollmentKey);
        (_secrets, _pending, _policy, _enrollment, _processor) = (null, null, null, null, null);
        clock.Clear();
    }

    private async Task TakeDownAsync(string reason, CancellationToken ct)
    {
        desktop.Suspend(reason);
        Leases.End();
        await _life.WaitAsync(ct);
        try
        {
            tunnel.Down();
            if (_up) await listener.StopAsync();
            _up = false;
        }
        finally
        {
            _life.Release();
        }
    }

    private void Record(string @event, string code)
    {
        if (_receipts is null || _secrets is null) return;
        if (!clock.TryNow(out var at)) at = time.GetUtcNow().ToUnixTimeMilliseconds();
        _receipts.Append(@event, code, at);
    }

    // ------------------------------------------------------------------------------------------------ the person here

    /// <summary>Stop. Kept across restarts: only <see cref="TurnOnAsync"/>, from this computer, undoes it.</summary>
    public async Task StopHereAsync()
    {
        desktop.Suspend("stopped_here");
        if (_state is not (AgentStates.On or AgentStates.Suspended)) return;
        store.Write(StoppedKey, [1]);
        await HaltAsync(AgentStates.Stopped, "stopped_here");
    }

    public async Task TurnOnAsync(CancellationToken ct)
    {
        if (_state != AgentStates.Stopped) return;
        store.Delete(StoppedKey);
        _state = AgentStates.On;
        Record("turned_on", "ok");
        await SyncAsync(ct);
        await UpAsync(ct);
    }

    public void TakenOver()
    {
        if (!Leases.PutOnHold(HoldReason.HumanTakeover)) return;
        desktop.Suspend("human_takeover");
        Record("held", "human_takeover");
    }

    public void Pause()
    {
        desktop.Suspend("paused_here");
        if (Leases.PutOnHold(HoldReason.PausedHere)) Record("held", "paused_here");
    }

    /// <summary>
    /// The person's own list of what Belay must leave alone here. It only ever takes away from what the clinic allows, nobody in
    /// Belay can lift it, and a task that was running waits until they let it go on.
    /// </summary>
    public void BlockHere(IReadOnlyList<Block> blocks)
    {
        var list = Blocks.Checked(blocks);
        Pause();
        store.Write(BlocksKey, Wire.Encode(new BlockList(list)));
        _blocks = list;
        Record("blocks_changed", "by_person");
    }

    public void Resume()
    {
        if (!Leases.ResumeByPerson()) return;
        desktop.Allow();
        Record("resumed", "by_person");
    }

    /// <summary>Called every few seconds. A lease nobody released still ends on time.</summary>
    public void Tick()
    {
        if (Leases.Current is not { } lease || (clock.TryNow(out var now) && now < lease.ExpiresAt)) return;
        desktop.Suspend("lease_expired");
        if (Leases.End(lease.Id)) Record("ended", "lease_expired");
    }

    public void CheckedByPerson()
    {
        if (!Leases.Uncertain) return;
        Leases.End();
        Leases.ClearUncertain();
        Record("checked", "by_person");
    }

    public async Task ConsentAsync(bool given, CancellationToken ct)
    {
        if (given)
        {
            store.Write(ConsentKey, [ConsentVersion]);
            Record("consent", "given");
            if (_state == AgentStates.On) await UpAsync(ct);
            return;
        }
        store.Delete(ConsentKey);
        Record("consent", "withdrawn");
        await StopHereAsync();
    }

    /// <summary>Locked, signed out or disconnected: the run is over, not paused. It starts again only with a new lease.</summary>
    public void SessionLocked()
    {
        _locked = true;
        desktop.Suspend("session_locked");
        if (Leases.End()) Record("ended", "session_locked");
    }

    public void SessionUnlocked() => _locked = false;

    public void DesktopLost()
    {
        if (Leases.End()) Record("ended", "desktop_lost");
    }

    public void UpdateStarted() => Record("update", "started_by_person");

    private static string Nonce() => Wire.B64(RandomNumberGenerator.GetBytes(18));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_enrolling is { } enrolling) await enrolling.CancelAsync();
        await TakeDownAsync("service_stopping", CancellationToken.None);
        _processor?.Dispose();
        _enrolling?.Dispose();
        _life.Dispose();
        _sync.Dispose();
    }
}
