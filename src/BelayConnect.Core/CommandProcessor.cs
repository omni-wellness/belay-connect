using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>Everything about this endpoint that a command is judged by.</summary>
public sealed record EndpointIdentity(string EndpointId, string OrganizationId);

/// <summary>
/// The service's judgement of one command from the tunnel. In order: signature, addressee, time, replay, lease, hold, scope,
/// approval. Only then does the desktop side see it, and it judges again what only it can see.
/// </summary>
public sealed class CommandProcessor(
    EndpointIdentity identity, TrustedClock clock, Desk desk, ReceiptLog receipts, ISecretStore store,
    IDesktopChannel desktop, Func<IReadOnlyDictionary<string, byte[]>> commandKeys,
    Func<IReadOnlyDictionary<string, byte[]>> approvalKeys, Func<EndpointPolicy?> policy, Func<SigningKey> key) : IDisposable
{
    /// <summary>No command is valid for longer than this, whatever it claims.</summary>
    public const long MaxLifetimeMs = 60_000;
    private const long FutureAllowanceMs = 5_000;
    private const string LeaseHighWater = "lease-high-water";
    private const string SpentApprovals = "spent-approvals";
    private sealed record Spent(string Id, long ExpiresAt);

    private readonly SemaphoreSlim _one = new(1, 1);

    public void Dispose() => _one.Dispose();

    public async Task<SignedEnvelope> ProcessAsync(SignedEnvelope envelope, CancellationToken ct)
    {
        // A command that cannot be tied to Belay's key gets no signed answer: there is nobody to answer.
        var body = Envelopes.Open<CommandBody>(Domains.Command, envelope, commandKeys());
        if (body.V != AdapterVersion.Current) throw new ProtocolException("version_unsupported");
        if (body.EndpointId != identity.EndpointId || body.OrganizationId != identity.OrganizationId)
            throw new ProtocolException("wrong_endpoint");

        if (body.Command.Kind == Kinds.ViewFrame) return await PictureAsync(body, ct);
        var person = body.Command.Kind is Kinds.PersonBegin or Kinds.PersonInput or Kinds.PersonEnd;
        if (body.Command.Kind == Kinds.PersonBegin)
        {
            // A person takes over at once; what Belay is in the middle of ends at its next check, and is waited for below. Only
            // after every check of the asking: one that is refused holds nothing up.
            try
            {
                Begin(body);
            }
            catch (ProtocolException e)
            {
                return Recorded(envelope, body, DesktopOutcome.Refused(e.Code), null, null);
            }
        }
        // One at a time. A second command waits for nothing: it is refused, so two runs never interleave.
        if (!await _one.WaitAsync(person ? 15_000 : 0, ct)) return Answer(body, DesktopOutcome.Refused("busy"), receipts.Hash);
        try
        {
            DesktopOutcome outcome;
            string? approvalId = null, who = null;
            try
            {
                if (person) (outcome, who) = await PersonAsync(body, ct);
                else (outcome, approvalId) = await RunAsync(body, ct);
            }
            catch (ProtocolException e)
            {
                outcome = DesktopOutcome.Refused(e.Code);
            }
            return Recorded(envelope, body, outcome, approvalId, who);
        }
        finally
        {
            _one.Release();
        }
    }

    private SignedEnvelope Recorded(SignedEnvelope envelope, CommandBody body, DesktopOutcome outcome, string? approvalId, string? who)
    {
        clock.TryNow(out var at);
        var act = body.Command.Act;
        var hash = receipts.Append(
            body.Command.Kind, outcome.Outcome == Outcomes.Ok ? "ok" : outcome.Outcome + ":" + outcome.Code, at, body.LeaseId,
            Digests.Sha256Hex(Wire.UnB64(envelope.Payload)), act?.AppId ?? body.Command.Observe?.AppId,
            act?.Action ?? body.Command.Input?.Type, approvalId, outcome.IdentifiersMatched, who);
        return Answer(body, outcome, hash);
    }

    private (long Now, EndpointPolicy Rules) Judge(CommandBody body)
    {
        if (!clock.TryNow(out var now)) throw new ProtocolException("clock_untrusted");
        if (body.ExpiresAt <= now) throw new ProtocolException("expired");
        if (body.IssuedAt > now + FutureAllowanceMs || body.ExpiresAt - body.IssuedAt > MaxLifetimeMs)
            throw new ProtocolException("lifetime_invalid");
        return (now, policy() ?? throw new ProtocolException("policy_missing"));
    }

    // -------------------------------------------------------------------------------- a person, through the live view

    private PersonBody Person(CommandBody body, long now)
    {
        var person = Envelopes.Open<PersonBody>(
            Domains.Person, body.Person ?? throw new ProtocolException("person_required"), approvalKeys());
        if (person.V != 1 || person.EndpointId != identity.EndpointId || person.OrganizationId != identity.OrganizationId
            || person.LeaseId != body.LeaseId || person.Person.Length is 0 or > 40 || person.Name.Length is 0 or > 80)
            throw new ProtocolException("wrong_endpoint");
        if (person.ExpiresAt <= now || person.IssuedAt > now + FutureAllowanceMs) throw new ProtocolException("expired");
        return person;
    }

    /// <summary>
    /// A picture spends no number and does not wait for Belay, so a person sees what is being done while it is done. The first
    /// one a person asks for in a lease is recorded; the pictures are kept nowhere.
    /// </summary>
    private async Task<SignedEnvelope> PictureAsync(CommandBody body, CancellationToken ct)
    {
        DesktopOutcome outcome;
        try
        {
            var (now, rules) = Judge(body);
            var lease = desk.Require(body.LeaseId, now);
            var person = Person(body, now);
            if (rules.Live is not (Live.Watch or Live.Control)) throw new ProtocolException("live_view_off");
            if (_watching != (lease.Id, person.Person))
            {
                _watching = (lease.Id, person.Person);
                receipts.Append("watched", "ok", now, lease.Id, person: person.Person);
            }
            outcome = await SendAsync(body, lease, rules, null, now, ct);
            if (outcome.Frame is { } frame)
                outcome = outcome with
                {
                    Frame = frame with { Holder = desk.Standing.Hold switch { HoldReason.None => "belay", HoldReason.UsedFromBelay => "from_belay", _ => "here" } },
                };
        }
        catch (ProtocolException e)
        {
            outcome = DesktopOutcome.Refused(e.Code);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException)
        {
            outcome = DesktopOutcome.Refused("desktop_lost");
        }
        return Answer(body, outcome, receipts.Hash);
    }

    private (string Lease, string Person) _watching;

    private (long Now, EndpointPolicy Rules, Lease Lease, PersonBody Person) Asked(CommandBody body)
    {
        var (now, rules) = Judge(body);
        var lease = desk.Require(body.LeaseId, now);
        desk.Spend(lease.Id, body.Seq);
        var person = Person(body, now);
        if (rules.Live != Live.Control) throw new ProtocolException("live_view_off");
        if (!lease.Scopes.Contains(Scopes.Act)) throw new ProtocolException("scope_missing");
        return (now, rules, lease, person);
    }

    private void Begin(CommandBody body)
    {
        var (now, rules, lease, person) = Asked(body);
        desk.BeginPerson(lease.Id, person.Person, person.Name);
        desk.Renew(lease.Id, rules.MaxLeaseSeconds, now, rules.MaxLeaseSeconds);
    }

    private async Task<(DesktopOutcome, string?)> PersonAsync(CommandBody body, CancellationToken ct)
    {
        if (body.Command.Kind == Kinds.PersonBegin)
        {
            // Taken above. Somebody at the computer may have come first while Belay's step was waited for.
            var grant = Person(body, Judge(body).Now);
            desk.RequirePerson(body.LeaseId, grant.Person);
            return (new DesktopOutcome(Outcomes.Ok, "ok"), grant.Person);
        }
        var (now, rules, lease, person) = Asked(body);
        switch (body.Command.Kind)
        {
            case Kinds.PersonEnd:
                desk.EndPerson(lease.Id, person.Person);
                return (new DesktopOutcome(Outcomes.Ok, "ok"), person.Person);
            default:
                desk.RequirePerson(lease.Id, person.Person);
                if (body.Command.Input is null) throw new ProtocolException("malformed");
                return (await SendAsync(body, lease, rules, null, now, ct), person.Person);
        }
    }

    // -------------------------------------------------------------------------------- Belay

    private async Task<(DesktopOutcome, string?)> RunAsync(CommandBody body, CancellationToken ct)
    {
        var (now, rules) = Judge(body);
        var command = body.Command;

        if (command.Kind == Kinds.LeaseAcquire)
        {
            var terms = command.Lease ?? throw new ProtocolException("malformed");
            // Stored before the lease exists, so an old acquire cannot be replayed even across a restart.
            var high = store.Read(LeaseHighWater) is { } bytes ? BitConverter.ToInt64(bytes) : 0;
            if (body.IssuedAt <= high) throw new ProtocolException("replayed");
            if (!desktop.Ready) throw new ProtocolException("desktop_unavailable");
            desk.RequireFree(terms.Scopes.Contains(Scopes.Act), now);
            store.Write(LeaseHighWater, BitConverter.GetBytes(body.IssuedAt));
            if (rules.AskBeforeEachTask && !await desktop.AskToStartAsync(terms.Purpose, ct))
                throw new ProtocolException("declined_here");
            if (!clock.TryNow(out now) || body.ExpiresAt <= now) throw new ProtocolException("expired");
            // Judged again in this: a person may have locked or stopped the computer while they were asked.
            desk.Acquire(body.LeaseId, terms, body.Seq, now, rules.MaxLeaseSeconds);
            return (new DesktopOutcome(Outcomes.Ok, "ok"), null);
        }

        var lease = desk.Require(body.LeaseId, now);
        desk.Spend(lease.Id, body.Seq);
        switch (command.Kind)
        {
            case Kinds.LeaseRenew:
                desk.RequireAuthority(lease.Id, Scopes.Observe);
                desk.Renew(lease.Id, command.Lease?.TtlSeconds ?? 0, now, rules.MaxLeaseSeconds);
                return (new DesktopOutcome(Outcomes.Ok, "ok"), null);
            case Kinds.LeaseRelease:
                desk.Release(lease.Id);
                return (new DesktopOutcome(Outcomes.Ok, "ok"), null);
            case Kinds.Windows:
            case Kinds.Window:
                desk.RequireAuthority(lease.Id, Scopes.Observe);
                if (command.Kind == Kinds.Window && command.Observe is null) throw new ProtocolException("malformed");
                if (command.Observe?.Patient is { } shown && shown.PatientRef != lease.PatientRef)
                    throw new ProtocolException("patient_not_leased");
                return (await SendAsync(body, lease, rules, null, now, ct), null);
            case Kinds.Act:
                return await ActAsync(body, lease, rules, now, ct);
            default:
                throw new ProtocolException("kind_unknown");
        }
    }

    private async Task<(DesktopOutcome, string?)> ActAsync(
        CommandBody body, Lease lease, EndpointPolicy rules, long now, CancellationToken ct)
    {
        var act = body.Command.Act ?? throw new ProtocolException("malformed");
        desk.RequireAuthority(lease.Id, Scopes.Act);
        var rule = rules.Apps.FirstOrDefault(app => app.AppId == act.AppId) ?? throw new ProtocolException("app_not_allowed");
        if (act.Patient is { } patient && patient.PatientRef != lease.PatientRef) throw new ProtocolException("patient_not_leased");

        string? digest = null, approvalId = null;
        var judgement = Sensitivity.Judge(rule, act);
        if (judgement == Judgement.PersonOnly) throw new ProtocolException("person_only");
        if (judgement == Judgement.Approval)
        {
            digest = Digests.Action(identity.EndpointId, lease.RunRef, act);
            approvalId = SpendApproval(body.Approval, digest, now);
        }

        // From here the action may take effect. The mark is lifted only by a verified result or a definite "not sent".
        desk.BeginAct(lease.Id);
        var ended = Happening.ActUnproved;
        try
        {
            var outcome = await SendAsync(body, lease, rules, digest, now, ct);
            if (outcome.Outcome is Outcomes.Verified or Outcomes.Refused) ended = Happening.ActProved;
            return (outcome, approvalId);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ProtocolException or TimeoutException)
        {
            return (DesktopOutcome.Uncertain("desktop_lost"), approvalId);
        }
        finally
        {
            // Whatever ended it. A step left as "being made" would block all others with nothing for a person to press.
            desk.Try(ended);
        }
    }

    private string SpendApproval(SignedEnvelope? envelope, string digest, long now)
    {
        if (envelope is null) throw new ProtocolException("approval_required");
        var approval = Envelopes.Open<ApprovalBody>(Domains.Approval, envelope, approvalKeys());
        if (approval.V != 1 || approval.EndpointId != identity.EndpointId || approval.OrganizationId != identity.OrganizationId)
            throw new ProtocolException("wrong_endpoint");
        if (approval.ExpiresAt <= now || approval.IssuedAt > now + FutureAllowanceMs) throw new ProtocolException("approval_expired");
        if (approval.ActionDigest != digest) throw new ProtocolException("approval_mismatch");
        var spent = store.Read(SpentApprovals) is { } bytes ? Wire.Decode<List<Spent>>(bytes) : [];
        if (spent.Any(item => item.Id == approval.ApprovalId)) throw new ProtocolException("approval_used");
        spent.RemoveAll(item => item.ExpiresAt <= now);
        spent.Add(new Spent(approval.ApprovalId, approval.ExpiresAt));
        store.Write(SpentApprovals, Wire.Encode(spent));
        return approval.ApprovalId;
    }

    private Task<DesktopOutcome> SendAsync(
        CommandBody body, Lease lease, EndpointPolicy rules, string? digest, long now, CancellationToken ct)
    {
        if (!desktop.Ready) return Task.FromResult(DesktopOutcome.Refused("desktop_unavailable"));
        var deadline = (int)Math.Min(body.ExpiresAt - now, 25_000);
        return desktop.ExecuteAsync(
            new DesktopRequest(body.Nonce, identity.EndpointId, lease.RunRef, lease.PatientRef, body.Command, rules, digest, deadline,
                lease.Scopes.Contains(Scopes.Observe)), ct);
    }

    private SignedEnvelope Answer(CommandBody body, DesktopOutcome outcome, string receiptHash)
    {
        clock.TryNow(out var at);
        return key().Sign(Domains.Result, new CommandResult(
            1, identity.EndpointId, body.LeaseId, body.Seq, body.Nonce, outcome.Outcome, outcome.Code, at, receiptHash,
            outcome.Windows, outcome.Nodes, outcome.Truncated, outcome.Frame));
    }
}
