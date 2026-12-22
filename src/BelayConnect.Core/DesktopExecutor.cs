using System.Globalization;
using System.Text;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// Carries out one verified command on the interactive desktop. Checks what only this side can see: which program owns the
/// window, which patient it shows, whether a person is using the computer, and whether the action did what was intended.
/// </summary>
public sealed class DesktopExecutor(
    IScreen screen, IHands hands, IProcessInspector processes, IPresence presence, TimeProvider time, ILiveView? live = null)
{
    /// <summary>The most that is kept of one window.</summary>
    private const int ActionNodes = 5000;
    // Most programs show a change at once; the few that do not are looked at again.
    private static readonly TimeSpan[] ReadbackWaits = [.. new[] { 50, 250, 500, 500, 850 }.Select(ms => TimeSpan.FromMilliseconds(ms))];
    private static readonly HashSet<string> Actions = ["press", "invoke", "focus", "select", "expand", "collapse", "set_text", "set_value"];

    private volatile bool _suspended = true;
    private volatile Seen? _seen;

    /// <summary>What the last step's own readback saw, for a step that follows at once.</summary>
    private sealed record Seen(string WindowId, bool Asking, string RunRef, long At, long Takeovers, NocaSnapshot Window);

    public void Suspend() => (_suspended, _seen) = (true, null);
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
            matched = PatientChecks.Count(rule, terms.Patient, request.PatientRef, snapshot.Nodes);
        }
        var (views, cut) = ScreenView.Of(Blocks.Without(request.Policy, snapshot.Nodes), request.Policy.Egress, terms.MaxNodes, terms.Find);
        return new DesktopOutcome(Outcomes.Ok, "ok", Nodes: views, Truncated: snapshot.Truncated || cut, IdentifiersMatched: matched);
    }

    private async Task<DesktopOutcome> ActAsync(DesktopRequest request, CancellationToken ct)
    {
        var act = request.Command.Act!;
        var takeovers = presence.TakeoverCount;
        if (!Actions.Contains(act.Action)) throw new ProtocolException("action_unknown");
        // What is used is always one control of one kind.
        if (act.Control.Role == "any" || (act.Readback.Control.Role == "any" && act.Readback.Expect != "exists")) throw new ProtocolException("malformed");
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

        // Read here first. The hands' own reading can take seconds in a large window, and most refusals need none of it.
        var before = JustSeen(rule, act, request, takeovers, window.Asking) ?? await screen.ReadAsync(act.WindowId, ActionNodes, ct);
        var (_, matched, problem) = Target(rule, act, request, before);
        if (problem is not null) return problem;
        // Nobody has touched the computer up to here. The window is brought forward, and a person is looked for again from there.
        Gate(takeovers);
        await screen.FrontAsync(act.WindowId, ct);
        takeovers = presence.TakeoverCount;
        // Then the hands' own, which the action is grounded in: the same checks on the same window, a moment later.
        var grounds = await hands.LookAsync(window, alone, ActionNodes, ct);
        var (target, _, changed) = Target(rule, act, request, grounds);
        if (changed is not null) return changed;
        Gate(takeovers);

        var sent = await hands.ActAsync(grounds.StateId, target!.Ref, act.Action, act.Text, request.RequestId,
            new Grounds(takeovers, PatientChecks.Places(rule, grounds.Nodes)), ct);
        if (sent.Dispatch == Dispatch.NotSent) return DesktopOutcome.Refused(sent.Why) with { IdentifiersMatched = matched };
        if (sent.Dispatch == Dispatch.Unknown) return DesktopOutcome.Uncertain("send_unconfirmed") with { IdentifiersMatched = matched };
        var outcome = await ReadBackAsync(request, rule, act, before.Nodes, sent.Input ?? takeovers, ct);
        return outcome with { IdentifiersMatched = matched };
    }

    /// <summary>
    /// The window as the step before this one was confirmed in, if that was a moment ago, for the same task, with nobody at the
    /// computer since, and the step can be done in it. It never refuses anything, and it is not what the action rests on: the
    /// hands read the window now, and every check is made again on that.
    /// </summary>
    private NocaSnapshot? JustSeen(AppRule rule, ActTerms act, DesktopRequest request, long takeovers, bool asking)
    {
        var seen = _seen;
        _seen = null;
        if (seen is null || seen.WindowId != act.WindowId || seen.Asking != asking || seen.RunRef != request.RunRef || seen.Takeovers != takeovers
            || time.GetElapsedTime(seen.At) > TimeSpan.FromMilliseconds(1500)) return null;
        try
        {
            return Target(rule, act, request, seen.Window).Problem is null ? seen.Window : null;
        }
        catch (ProtocolException)
        {
            return null;
        }
    }

    /// <summary>The one control the step names, if everything about it and the chart is as it must be.</summary>
    private static (NocaNode? Node, int? Matched, DesktopOutcome? Problem) Target(
        AppRule rule, ActTerms act, DesktopRequest request, NocaSnapshot window)
    {
        // Part of a window cannot show that a control is the only one of its name, or that a second patient is not open.
        if (window.Truncated) throw new ProtocolException("window_too_large");
        var matched = PatientChecks.Count(rule, act.Patient, request.PatientRef, window.Nodes);
        var found = Controls.Find(window.Nodes, act.Control);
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
        // Windows' automation would still press it, and no program expects that.
        if (target.States.Contains(NocaNode.Behind)) throw new ProtocolException("question_open");
        if (!target.Enabled) throw new ProtocolException("control_disabled");
        if (!target.Actions.Contains(act.Action)) throw new ProtocolException("action_unavailable");
        // An expectation that already holds would "verify" an action that did nothing.
        if (act.Action is not "focus" && Holds(window.Nodes, act.Readback)) throw new ProtocolException("already_so");
        return (target, matched, null);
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
                PatientChecks.Count(rule, act.Patient, request.PatientRef, after.Nodes);
                if (!Holds(after.Nodes, act.Readback)) continue;
                // A person's own typing could have made it true.
                if (presence.TakeoverCount != takeovers) return DesktopOutcome.Uncertain("human_takeover");
                _seen = new Seen(act.WindowId, after.Nodes.Any(node => node.States.Contains(NocaNode.Behind)), request.RunRef, time.GetTimestamp(), takeovers, after);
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
        return (rule, window, all.Count(item => NocaHands.Alike(item, window)) == 1);
    }

    private static bool Blocked(AppRule rule, NocaWindow window, EndpointPolicy policy) =>
        Blocks.HasProgram(policy, rule.ExecutableName) || Blocks.HasWords(policy, window.Title);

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

    private static bool Holds(IReadOnlyList<NocaNode> nodes, Readback readback)
    {
        var found = Controls.Find(nodes, readback.Control);
        return readback.Expect switch
        {
            "absent" => found.Count == 0,
            // Of something not seen yet only its name can be known, and it may be both a button and the words on it.
            "exists" => readback.Control.Role == "any" ? found.Count > 0 : found.Count == 1,
            "value_equals" => found.Count == 1 && readback.Value is { } value && !found[0].Protected
                && (found[0].Value ?? found[0].Text) == value,
            // Named by the control that was used: it is now behind something the program asks.
            "asks" => found.Count == 1 && found[0].States.Contains(NocaNode.Behind),
            "has_state" when readback.Value is "unchecked" => found.Count == 1 && !found[0].States.Contains("checked"),
            "has_state" => readback.Value is "selected" or "expanded" or "collapsed" or "checked"
                ? found.Count == 1 && found[0].States.Contains(readback.Value)
                : throw new ProtocolException("readback_unknown"),
            _ => throw new ProtocolException("readback_unknown"),
        };
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most];
}
