using System.Globalization;
using System.Text;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// Carries out one verified command on the interactive desktop. Checks what only this side can see: which program owns the
/// window, which patient it shows, whether a person is using the computer, and whether the action did what was intended.
/// </summary>
public sealed class DesktopExecutor(
    IScreen screen, INoca noca, IProcessInspector processes, IPresence presence, TimeProvider time, ILiveView? live = null)
{
    /// <summary>The most the controller will keep of one window.</summary>
    private const int ActionNodes = 5000;
    // The controller has already walked the window once more by the time it answers, so the first look can be soon.
    private static readonly TimeSpan[] ReadbackWaits = [.. new[] { 50, 250, 500, 500, 850 }.Select(ms => TimeSpan.FromMilliseconds(ms))];
    private static readonly HashSet<string> Actions = ["press", "invoke", "focus", "select", "expand", "collapse", "set_text", "set_value"];
    private static readonly string[] DateFormats =
        ["M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "M-d-yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d MMM yyyy", "yyyyMMdd"];

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _known = new();
    private volatile bool _suspended = true;

    public void Suspend() => _suspended = true;
    public void Allow() => _suspended = false;

    public async Task<DesktopOutcome> ExecuteAsync(DesktopRequest request, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(request.DeadlineMs, 1)));
        try
        {
            // The live view goes on while Belay is held: that is when a person looks.
            if (request.Command.Kind is Kinds.ViewFrame or Kinds.PersonInput) return Person(request);
            Gate(null);
            return request.Command.Kind switch
            {
                Kinds.Windows => await WindowsAsync(request, limit.Token),
                Kinds.Window => await ObserveAsync(request, limit.Token),
                Kinds.Act => await ActAsync(request, limit.Token),
                _ => DesktopOutcome.Refused("kind_unknown"),
            };
        }
        catch (ProtocolException e)
        {
            return DesktopOutcome.Refused(e.Code);
        }
        // Everything that may follow a sent action is caught inside ActAsync; here nothing has been sent.
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            return DesktopOutcome.Refused("controller_unavailable");
        }
    }

    private DesktopOutcome Person(DesktopRequest request)
    {
        if (live is null) throw new ProtocolException("live_view_off");
        if (presence.Locked) throw new ProtocolException("session_locked");
        if (request.Command.Kind == Kinds.ViewFrame) return new DesktopOutcome(Outcomes.Ok, "ok", Frame: live.Picture(request.Policy));
        live.Input(request.Command.Input!, request.Policy);
        return new DesktopOutcome(Outcomes.Ok, "ok");
    }

    private void Gate(long? takeoversBefore)
    {
        if (_suspended) throw new ProtocolException("suspended");
        if (presence.Locked) throw new ProtocolException("session_locked");
        if (takeoversBefore is { } before && presence.TakeoverCount != before) throw new ProtocolException("human_takeover");
    }

    private async Task<DesktopOutcome> WindowsAsync(DesktopRequest request, CancellationToken ct)
    {
        var (views, hidden) = (new List<WindowView>(), false);
        foreach (var window in await screen.WindowsAsync(ct))
        {
            if (Owner(window, request.Policy) is not { } rule) continue;
            if (Blocked(rule, window, request.Policy))
            {
                hidden = true;
                continue;
            }
            // A title often names the open patient, so it is a value and leaves only where values may.
            views.Add(new WindowView(window.RootId, rule.AppId, request.Policy.Egress.Values ? Cut(window.Title, 200) : "", window.Active));
        }
        // Otherwise Belay would ask the person to open what they have blocked.
        if (views.Count == 0 && hidden) throw new ProtocolException("blocked");
        return new DesktopOutcome(Outcomes.Ok, "ok", Windows: views);
    }

    private async Task<DesktopOutcome> ObserveAsync(DesktopRequest request, CancellationToken ct)
    {
        var terms = request.Command.Observe!;
        var (rule, _, _) = await WindowAsync(terms.AppId, terms.WindowId, request.Policy, ct);
        // The whole window is walked and then cut: a limit on the walk would drop its end, and say nothing of what was there.
        var snapshot = await screen.ReadAsync(terms.WindowId, ActionNodes, ct);
        Gate(null);
        int? matched = null;
        if (terms.Patient is not null)
        {
            if (snapshot.Truncated) throw new ProtocolException("window_too_large");
            matched = CheckPatient(rule, terms.Patient, request.PatientRef, snapshot.Nodes);
        }
        var (views, cut) = ScreenView.Of(Blocks.Without(request.Policy, snapshot.Nodes), request.Policy.Egress, terms.MaxNodes, terms.Find);
        return new DesktopOutcome(Outcomes.Ok, "ok", Nodes: views, Truncated: snapshot.Truncated || cut, IdentifiersMatched: matched);
    }

    private async Task<DesktopOutcome> ActAsync(DesktopRequest request, CancellationToken ct)
    {
        var act = request.Command.Act!;
        var takeovers = presence.TakeoverCount;
        if (!Actions.Contains(act.Action)) throw new ProtocolException("action_unknown");
        var writes = act.Action is "set_text" or "set_value";
        if (writes != (act.Text is not null)) throw new ProtocolException("malformed");
        var (rule, window, alone) = await WindowAsync(act.AppId, act.WindowId, request.Policy, ct);
        if (!rule.Actions.Contains(act.Action)) throw new ProtocolException("action_not_allowed");
        if (Sensitivity.IsSignIn(act.Control.Name) || (act.Control.Within is { } within && Sensitivity.IsSignIn(within)))
            throw new ProtocolException("sign_in_is_yours");
        if (Blocks.HasWords(request.Policy, act.Control.Name, act.Control.Within, act.Readback.Control.Name, act.Readback.Control.Within))
            throw new ProtocolException("blocked");
        if (rule.Denied.Any(denied => Sensitivity.Same(denied, act.Control))) throw new ProtocolException("control_denied");
        var judgement = Sensitivity.Judge(rule, act);
        if (judgement == Judgement.PersonOnly) throw new ProtocolException("person_only");
        if (judgement == Judgement.Approval
            && request.ApprovedDigest != Digests.Action(request.EndpointId, request.RunRef, act))
            throw new ProtocolException("approval_required");

        // Read here first. The controller's own reading takes seconds in a large window, and most refusals need none of it.
        var before = await screen.ReadAsync(act.WindowId, ActionNodes, ct);
        var (_, matched, problem) = Target(rule, act, request, before);
        if (problem is not null) return problem;
        // Nobody has touched the computer up to here. The window is brought forward, and a person is looked for again from there.
        Gate(takeovers);
        await screen.FrontAsync(act.WindowId, ct);
        takeovers = presence.TakeoverCount;
        // Then the controller's, which the action is grounded in: the same checks on the same window, a moment later.
        var grounds = await GroundsAsync(window, alone, ct);
        var (target, _, changed) = Target(rule, act, request, grounds);
        if (changed is not null) return changed;
        Gate(takeovers);

        var sent = await noca.ActAsync(grounds.StateId, target!.Ref, act.Action, act.Text, request.RequestId, ct);
        if (sent == Dispatch.NotSent) return DesktopOutcome.Refused("not_sent") with { IdentifiersMatched = matched };
        if (sent == Dispatch.Unknown) return DesktopOutcome.Uncertain("send_unconfirmed") with { IdentifiersMatched = matched };
        var outcome = await ReadBackAsync(request, rule, act, before.Nodes, takeovers, ct);
        return outcome with { IdentifiersMatched = matched };
    }

    /// <summary>The one control the step names, if everything about it and the chart is as it must be.</summary>
    private static (NocaNode? Node, int? Matched, DesktopOutcome? Problem) Target(
        AppRule rule, ActTerms act, DesktopRequest request, NocaSnapshot window)
    {
        // Part of a window cannot show that a control is the only one of its name, or that a second patient is not open.
        if (window.Truncated) throw new ProtocolException("window_too_large");
        var matched = CheckPatient(rule, act.Patient, request.PatientRef, window.Nodes);
        var found = Find(window.Nodes, act.Control);
        if (found.Count != 1)
        {
            // The patient was checked first, so what is shown here is of the right chart.
            return (null, matched, DesktopOutcome.Refused(found.Count == 0 ? "control_missing" : "control_ambiguous") with
            {
                IdentifiersMatched = matched,
                Nodes = request.MayShow ? ScreenView.Like(Blocks.Without(request.Policy, window.Nodes), act.Control, request.Policy.Egress) : null,
            });
        }
        var target = found[0];
        if (Blocks.In(request.Policy, window.Nodes).Contains(target.Ref)) throw new ProtocolException("blocked");
        if (target.Protected) throw new ProtocolException("sign_in_is_yours");
        if (!target.Enabled) throw new ProtocolException("control_disabled");
        if (!target.Actions.Contains(act.Action)) throw new ProtocolException("action_unavailable");
        // An expectation that already holds would "verify" an action that did nothing.
        if (act.Action is not "focus" && Holds(window.Nodes, act.Readback)) throw new ProtocolException("already_so");
        return (target, matched, null);
    }

    private async Task<NocaSnapshot> GroundsAsync(NocaWindow window, bool alone, CancellationToken ct)
    {
        // Listing every window costs the controller over a second on Windows. Its name for a window does not change while the
        // window lives, so a match once made is used until the controller says otherwise.
        if (_known.TryGetValue(window.RootId, out var root))
        {
            try
            {
                return await noca.SnapshotAsync(root, forAction: true, ActionNodes, ct);
            }
            catch (ProtocolException e) when (e.Code == "controller_refused")
            {
                _known.TryRemove(window.RootId, out _);
            }
        }
        root = await SameWindowAsync(window, alone, ct);
        var grounds = await noca.SnapshotAsync(root, forAction: true, ActionNodes, ct);
        _known[window.RootId] = root;
        return grounds;
    }

    private async Task<DesktopOutcome> ReadBackAsync(
        DesktopRequest request, AppRule rule, ActTerms act, IReadOnlyList<NocaNode> before, long takeovers, CancellationToken ct)
    {
        var code = "readback_mismatch";
        try
        {
            foreach (var wait in ReadbackWaits)
            {
                await Task.Delay(wait, time, ct);
                var after = await screen.ReadAsync(act.WindowId, ActionNodes, ct);
                if (after.Truncated)
                {
                    code = "window_too_large";
                    continue;
                }
                CheckPatient(rule, act.Patient, request.PatientRef, after.Nodes);
                if (!Holds(after.Nodes, act.Readback)) continue;
                // A person's own typing could have made it true.
                if (presence.TakeoverCount != takeovers) return DesktopOutcome.Uncertain("human_takeover");
                return new DesktopOutcome(Outcomes.Verified, "ok", Nodes: request.MayShow
                    ? ScreenView.New(Blocks.Without(request.Policy, before), Blocks.Without(request.Policy, after.Nodes), request.Policy.Egress) : null);
            }
        }
        catch (ProtocolException e)
        {
            code = e.Code;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            code = "readback_unavailable";
        }
        return DesktopOutcome.Uncertain(code);
    }

    private async Task<(AppRule Rule, NocaWindow Window, bool Alone)> WindowAsync(string appId, string windowId, EndpointPolicy policy, CancellationToken ct)
    {
        var all = await screen.WindowsAsync(ct);
        var window = all.SingleOrDefault(item => item.RootId == windowId)
            ?? throw new ProtocolException("window_gone");
        var rule = Owner(window, policy);
        if (rule is null || rule.AppId != appId) throw new ProtocolException("app_not_allowed");
        if (Blocked(rule, window, policy)) throw new ProtocolException("blocked");
        return (rule, window, all.Count(item => Alike(item, window)) == 1);
    }

    private static bool Blocked(AppRule rule, NocaWindow window, EndpointPolicy policy) =>
        Blocks.HasProgram(policy, rule.ExecutableName) || Blocks.HasWords(policy, window.Title);

    private static bool Alike(NocaWindow one, NocaWindow other) =>
        one.ProcessId == other.ProcessId && one.Title == other.Title && one.Bounds == other.Bounds;

    /// <summary>
    /// The acting credential's own id for the window that was read. The two are matched by everything the controller says of a
    /// window, and must match one to one: two alike could be two charts.
    /// </summary>
    private async Task<string> SameWindowAsync(NocaWindow window, bool alone, CancellationToken ct)
    {
        var found = (await noca.WindowsAsync(true, window.ProcessId, ct)).Where(other => Alike(other, window)).ToList();
        if (!alone || found.Count > 1) throw new ProtocolException("window_ambiguous");
        return found.Count == 1 ? found[0].RootId : throw new ProtocolException("window_changed");
    }

    private AppRule? Owner(NocaWindow window, EndpointPolicy policy)
    {
        if (window.ProcessId is not { } pid || processes.Identify(pid) is not { PublisherThumbprint: { } publisher, Elevated: false } process)
            return null;
        if (Sensitivity.NeverControlled(process.ExecutableName)) return null;
        // The name alone proves nothing; the publisher's certificate is what ties the window to the program.
        return policy.Apps.FirstOrDefault(rule =>
            string.Equals(rule.ExecutableName, process.ExecutableName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(rule.PublisherThumbprint, publisher, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>At least two different identifiers, every one of them read where the policy says it is shown, all matching.</summary>
    private static int? CheckPatient(AppRule rule, PatientCheck? check, string? patientRef, IReadOnlyList<NocaNode> nodes)
    {
        if (check is not { } patient)
        {
            if (rule.PatientContext) throw new ProtocolException("patient_required");
            return null;
        }
        if (patient.PatientRef != patientRef) throw new ProtocolException("patient_not_leased");
        if (patient.Identifiers.Select(item => item.Kind).Distinct().Count() < 2) throw new ProtocolException("patient_identifiers_too_few");
        foreach (var identifier in patient.Identifiers)
        {
            if (!rule.PatientIdentifiers.TryGetValue(identifier.Kind, out var locator))
                throw new ProtocolException("patient_identifier_unknown");
            var shown = Shown(One(nodes, locator));
            var expected = Normal(identifier.Kind, identifier.Expected);
            if (expected.Length == 0 || shown is null || Normal(identifier.Kind, shown) != expected)
                throw new ProtocolException("patient_mismatch");
        }
        return patient.Identifiers.Count;
    }

    private static string Normal(string kind, string value)
    {
        var text = string.Join(' ', value.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (kind != "dob") return text.ToUpperInvariant();
        return DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "";
    }

    private static string? Shown(NocaNode node) => node.Protected ? null : node.Value ?? node.Text ?? node.Name;

    private static NocaNode One(IReadOnlyList<NocaNode> nodes, ControlLocator locator)
    {
        var found = Find(nodes, locator);
        return found.Count switch
        {
            1 => found[0],
            0 => throw new ProtocolException("control_missing"),
            _ => throw new ProtocolException("control_ambiguous"),
        };
    }

    private static List<NocaNode> Find(IReadOnlyList<NocaNode> nodes, ControlLocator locator)
    {
        var byRef = nodes.ToDictionary(node => node.Ref);
        return [.. nodes.Where(node =>
            (string.Equals(node.Role, locator.Role, StringComparison.OrdinalIgnoreCase)
                || (locator.Role == "field" && node.Value is { } value && value != node.Name))
            && string.Equals(node.Name?.Trim() ?? "", locator.Name.Trim(), StringComparison.Ordinal)
            && (locator.Within is null || Ancestors(node, byRef).Any(parent => parent.Name?.Trim() == locator.Within.Trim())))];
    }

    private static IEnumerable<NocaNode> Ancestors(NocaNode node, Dictionary<string, NocaNode> byRef)
    {
        // Bounded: a controller that answers with a cycle of parents must not hang the check.
        for (var i = 0; i < 64 && node.ParentRef is { } parent && byRef.TryGetValue(parent, out var next); i++)
            yield return node = next;
    }

    private static bool Holds(IReadOnlyList<NocaNode> nodes, Readback readback)
    {
        var found = Find(nodes, readback.Control);
        return readback.Expect switch
        {
            "absent" => found.Count == 0,
            "exists" => found.Count == 1,
            "value_equals" => found.Count == 1 && readback.Value is { } value && !found[0].Protected
                && (found[0].Value ?? found[0].Text) == value,
            "has_state" => readback.Value is "selected" or "expanded" or "collapsed" or "checked"
                ? found.Count == 1 && found[0].States.Contains(readback.Value)
                : throw new ProtocolException("readback_unknown"),
            _ => throw new ProtocolException("readback_unknown"),
        };
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most];
}
