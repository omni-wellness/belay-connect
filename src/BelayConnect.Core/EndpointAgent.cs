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
/// The endpoint's whole life, on the service side. Where it stands is <see cref="Desk"/>'s alone; this does what follows from
/// it: the tunnel, the listener, the keys and the record.
/// </summary>
public sealed class EndpointAgent(
    ISecretStore store, BackendClient backend, ITunnel tunnel, ICommandListener listener, IDesktopChannel desktop,
    TrustedClock clock, TimeProvider time, UpdateVerifier updates, string receiptPath, string version) : IAsyncDisposable
{
    private const string SecretsKey = "device-secrets";
    private const string PendingKey = "device-secrets-pending";
    private const string EnrollmentKey = "enrollment";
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
    private EnrollmentView? _view;
    private string? _problem;
    private UpdateManifest? _update;
    private int _disposed;

    public Desk Desk { get; } = new(store, desktop);
    public string State => Desk.Life;
    public ReceiptLog? Receipts => _receipts;
    public UpdateManifest? Update => _update;
    public string? EndpointId => _enrollment?.EndpointId;

    public AgentStatus Status()
    {
        var (lease, standing) = (Desk.Current, Desk.Standing);
        var policy = _policy;
        return new AgentStatus(
            standing.Life, _up && tunnel.Connected, _enrollment?.OrganizationName, store.Read(ConsentKey) is not null, lease?.Purpose,
            lease is null ? [] : [.. lease.Scopes.Order()], policy is null ? [] : [.. policy.Apps.Where(app => !Blocks.HasProgram(Blocks.With(policy, _blocks)!, app.ExecutableName)).Select(app => app.DisplayName)],
            standing.Hold switch { HoldReason.HumanTakeover => "you_took_over", HoldReason.PausedHere => "paused",
                HoldReason.UsedFromBelay => "used_from_belay", _ => "" },
            standing.Step == Step.Unproved, _view, _problem, _update?.Version, Desk.PersonName,
            [.. (policy?.Apps ?? []).Select(app => new ProgramName(app.DisplayName, app.ExecutableName))], _blocks, policy?.Blocked ?? []);
    }

    /// <summary>What the desktop app needs to run the controller, and whether it may run at all right now.</summary>
    public DesktopConfiguration DesktopSettings() =>
        new(_enrollment?.Tunnel.Address ?? "", 0, _up && Desk.Standing is { Life: AgentStates.On, Locked: false });

    /// <summary>At boot, before anybody signs in. The tunnel comes up; nothing can be done on a desktop until there is one.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        await _life.WaitAsync(ct);
        try
        {
            if (BlockedHere() is not { } blocks)
            {
                // What must be left alone is not known, so nothing is used.
                Desk.Try(Happening.Unreadable);
                return;
            }
            _blocks = blocks;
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
                Desk.Try(Happening.Unreadable);
                return;
            }
            Desk.Load();
            if (Desk.Uncertain) Record("restart", "check_needed");
        }
        finally
        {
            _life.Release();
        }
        await UpAsync(ct);
    }

    /// <summary>The list of the person here, or null when it cannot be read.</summary>
    private IReadOnlyList<Block>? BlockedHere()
    {
        try
        {
            return store.Read(BlocksKey) is { } blocks ? Wire.Decode<BlockList>(blocks).Blocks : [];
        }
        catch (ProtocolException)
        {
            return null;
        }
    }

    private void Assemble()
    {
        var enrollment = _enrollment!;
        _receipts = new ReceiptLog(store, receiptPath, enrollment.EndpointId, enrollment.OrganizationId, () => _secrets!.Signing());
        _processor?.Dispose();
        _processor = new CommandProcessor(
            new EndpointIdentity(enrollment.EndpointId, enrollment.OrganizationId), clock, Desk, _receipts, store, desktop,
            () => Keys("command"), () => Keys("approval"), () => Blocks.With(_policy, _blocks), () => _secrets!.Signing());
    }

    private Dictionary<string, byte[]> Keys(string use) =>
        _enrollment!.Keys.Where(key => key.Uses.Contains(use)).ToDictionary(key => key.KeyId, key => Wire.UnB64(key.PublicKey));

    private async Task UpAsync(CancellationToken ct)
    {
        await _life.WaitAsync(ct);
        try
        {
            if (_up || State != AgentStates.On || store.Read(ConsentKey) is null) return;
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

    public Task<SignedEnvelope> CommandAsync(SignedEnvelope envelope, CancellationToken ct)
    {
        var standing = Desk.Standing;
        return standing is { Life: AgentStates.On, Locked: false } && _processor is { } processor
            ? processor.ProcessAsync(envelope, ct)
            : throw new ProtocolException(standing.Locked ? "session_locked" : "endpoint_off");
    }

    // ------------------------------------------------------------------------------------------------ enrollment

    /// <summary>Asked for by the person at the computer. A second ask replaces the first one's code.</summary>
    public async Task<EnrollmentView> EnrollAsync(string machineLabel, CancellationToken ct)
    {
        if (Desk.Standing.Next(Happening.PairAsked) is null) throw new ProtocolException("already_enrolled");
        if (store.Read(ConsentKey) is null) throw new ProtocolException("consent_needed");
        if (_enrolling is { } old) await old.CancelAsync();
        var secrets = DeviceSecrets.Create();
        var key = secrets.Signing();
        var authorization = await backend.AuthorizeAsync(key.Sign(Domains.Enrollment, new EnrollmentBody(
            1, BackendClient.ClientId, Wire.B64(key.PublicKey), secrets.TunnelPublicKey(), secrets.TlsCertificateText(),
            machineLabel.Trim() is { Length: > 0 } label ? label[..Math.Min(label.Length, 60)] : "Workstation", version,
            time.GetUtcNow().ToUnixTimeMilliseconds(), Nonce())), ct);
        var view = new EnrollmentView(
            authorization.UserCode,
            Digests.VerificationCode(
                Wire.B64(key.PublicKey), secrets.TunnelPublicKey(), secrets.TlsCertificateText(), authorization.Challenge),
            authorization.VerificationUriComplete, authorization.ExpiresIn);
        await _life.WaitAsync(ct);
        try
        {
            // While Belay was asked, an earlier code may have been accepted, or another have been asked for.
            if (!Desk.Try(Happening.PairAsked)) throw new ProtocolException("already_enrolled");
            if (_enrolling is { } other) await other.CancelAsync();
            var stop = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(authorization.ExpiresIn, 30, 1800)));
            (_view, _problem, _enrolling) = (view, null, stop);
            _ = PollAsync(secrets, authorization, stop);
        }
        finally
        {
            _life.Release();
        }
        return view;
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
                        await KeepAsync(secrets, enrollment!, stop);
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
        catch (OperationCanceledException)
        {
        }
        catch (ProtocolException e)
        {
            problem = e.Code;
        }
        await _life.WaitAsync();
        try
        {
            // Replaced by a newer code, whose state this must not touch.
            if (_enrolling == stop && Desk.Try(Happening.PairFailed)) (_view, _problem) = (null, problem);
        }
        finally
        {
            _life.Release();
        }
    }

    private async Task KeepAsync(DeviceSecrets secrets, Enrollment enrollment, CancellationTokenSource stop)
    {
        TunnelConfiguration.From(enrollment.Tunnel, secrets.TunnelPrivateKey);
        if (enrollment.V != 1 || !enrollment.Keys.Any(key => key.Uses.Contains("command"))
            || !enrollment.Keys.Any(key => key.Uses.Contains("desired")))
            throw new ProtocolException("enrollment_invalid");
        await _life.WaitAsync(stop.Token);
        try
        {
            if (_enrolling != stop) throw new OperationCanceledException();
            // A new endpoint starts a new record; the old one is kept beside it.
            if (File.Exists(receiptPath)) File.Move(receiptPath, $"{receiptPath}.{time.GetUtcNow():yyyyMMddHHmmss}");
            store.Delete("receipt-head");
            store.Delete("lease-high-water");
            store.Delete(PendingKey);
            // The old enrollment first and the new one last: cut off in between, this computer is not paired, never half of each.
            store.Delete(EnrollmentKey);
            store.Write(SecretsKey, Wire.Encode(secrets));
            store.Write(EnrollmentKey, Wire.Encode(enrollment));
            (_secrets, _pending, _enrollment, _policy) = (secrets, null, enrollment, null);
            Assemble();
            _receipts!.Append("enrolled", "ok", time.GetUtcNow().ToUnixTimeMilliseconds());
            (_view, _problem) = (null, null);
            if (BlockedHere() is null)
            {
                // It cannot be got back, and they are told: otherwise they would think it still held.
                store.Delete(BlocksKey);
                _problem = "blocks_lost";
                _receipts.Append("blocks_changed", "lost", time.GetUtcNow().ToUnixTimeMilliseconds());
            }
            Desk.Try(Happening.Paired);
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
            || State is AgentStates.Revoked or AgentStates.Broken) return;
        var nonce = Nonce();
        var asked = clock.Mark();
        var request = new SyncRequest(
            1, enrollment.EndpointId, nonce, time.GetUtcNow().ToUnixTimeMilliseconds(), version, State, _policy?.Version ?? 0,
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
            await HaltAsync(Happening.Revoked, "key_unknown");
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
                await HaltAsync(Happening.Revoked, "revoked");
                return;
            case "suspended":
                await HaltAsync(Happening.Suspended, "suspended");
                break;
            // Only what an administrator paused. A person's Stop, however close it came, is not undone from Belay.
            case "active" when Desk.Try(Happening.Unsuspended):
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
        await UpAsync(ct);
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
        // Changed while it is down and before it can be brought up again, so it never comes up with the old ones.
        await TakeDownAsync(ct, () =>
        {
            store.Write(SecretsKey, Wire.Encode(next));
            store.Delete(PendingKey);
            (_secrets, _pending) = (next, null);
        });
        Record("keys_changed", "ok");
    }

    // ------------------------------------------------------------------------------------------------ ending access

    /// <summary>Stops the desktop first, without waiting for anything; the tunnel and the record follow.</summary>
    private async Task HaltAsync(Happening why, string code)
    {
        if (!Desk.Try(why)) return;
        await TakeDownAsync(CancellationToken.None);
        Record(why switch { Happening.Revoked => AgentStates.Revoked, Happening.Suspended => AgentStates.Suspended, _ => AgentStates.Stopped }, code);
        if (why != Happening.Revoked) return;
        store.Delete(SecretsKey);
        store.Delete(PendingKey);
        store.Delete(EnrollmentKey);
        (_secrets, _pending, _policy, _enrollment, _processor) = (null, null, null, null, null);
        clock.Clear();
    }

    private async Task TakeDownAsync(CancellationToken ct, Action? then = null)
    {
        Desk.Try(Happening.Lost);
        await _life.WaitAsync(ct);
        try
        {
            tunnel.Down();
            if (_up) await listener.StopAsync();
            _up = false;
            then?.Invoke();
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
    public Task StopHereAsync() => HaltAsync(Happening.StoppedHere, "stopped_here");

    public async Task TurnOnAsync(CancellationToken ct)
    {
        if (!Desk.Try(Happening.TurnedOn)) return;
        Record("turned_on", "ok");
        await SyncAsync(ct);
        await UpAsync(ct);
    }

    public void TakenOver()
    {
        if (Desk.Try(Happening.TookOver)) Record("held", "human_takeover");
    }

    public void Pause()
    {
        if (Desk.Try(Happening.Paused)) Record("held", "paused_here");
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
        (_blocks, _problem) = (list, null);
        Record("blocks_changed", "by_person");
    }

    public void Resume()
    {
        if (Desk.Try(Happening.LetGoOn)) Record("resumed", "by_person");
    }

    /// <summary>Called every few seconds. A lease nobody released still ends on time.</summary>
    public void Tick()
    {
        if (Desk.RunOut(clock.TryNow(out var now) ? now : null)) Record("ended", "lease_expired");
    }

    public void CheckedByPerson()
    {
        if (Desk.Try(Happening.Checked)) Record("checked", "by_person");
    }

    public async Task ConsentAsync(bool given, CancellationToken ct)
    {
        if (given)
        {
            store.Write(ConsentKey, [ConsentVersion]);
            Record("consent", "given");
            await UpAsync(ct);
            return;
        }
        store.Delete(ConsentKey);
        Record("consent", "withdrawn");
        await StopHereAsync();
    }

    /// <summary>Locked, signed out or disconnected: the run is over, not paused. It starts again only with a new lease.</summary>
    public void SessionLocked()
    {
        var had = Desk.Current is not null;
        if (Desk.Try(Happening.Locked) && had) Record("ended", "session_locked");
    }

    public void SessionUnlocked() => Desk.Try(Happening.Unlocked);

    public void DesktopLost()
    {
        if (Desk.Try(Happening.Lost)) Record("ended", "desktop_lost");
    }

    public void UpdateStarted() => Record("update", "started_by_person");

    private static string Nonce() => Wire.B64(RandomNumberGenerator.GetBytes(18));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_enrolling is { } enrolling) await enrolling.CancelAsync();
        await TakeDownAsync(CancellationToken.None);
        _processor?.Dispose();
        _enrolling?.Dispose();
        _life.Dispose();
        _sync.Dispose();
    }
}
