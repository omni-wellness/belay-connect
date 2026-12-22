using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Pattern = Windows.Win32.UI.Accessibility.UIA_PATTERN_ID;
using Property = Windows.Win32.UI.Accessibility.UIA_PROPERTY_ID;

namespace BelayConnect.Desktop;

/// <summary>
/// The far end of <see cref="OwnHands"/>. It looks at a window and keeps hold of its controls. Then it acts on one of them, once,
/// if that same control is still what was seen and a person could use it. Holding on to a control is not finding it again by
/// name: if the program has put another in its place, nothing is pressed.
/// </summary>
internal static class Hands
{
    /// <summary>What was seen last. Used by one action and then forgotten, so none is ever sent twice.</summary>
    private sealed record Look(string Id, TopWindow Window, NocaSnapshot Seen, List<IUIAutomationElement> Controls);

    private static readonly HashSet<string> MovesByFocus = ["radio_button", "tab", "list_item", "tree_item"];
    private static Look? _look;

    public static void Serve()
    {
        // Automation's own threading rules: not on the thread that would show windows.
        var work = new Thread(Listen);
        work.SetApartmentState(ApartmentState.MTA);
        work.Start();
        work.Join();
    }

    private static void Listen()
    {
        var utf8 = new UTF8Encoding(false);
        using var asks = new StreamReader(Console.OpenStandardInput(), utf8);
        using var answers = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        var automation = WindowsScreen.Automation();
        while (asks.ReadLine() is { } line)
        {
            var ask = JsonSerializer.Deserialize<HandsAsk>(line, Wire.Json)!;
            answers.WriteLine(JsonSerializer.Serialize(Answer(automation, ask), Wire.Json));
        }
        // The app is gone. A press still waiting for a program would otherwise keep this here.
        Environment.Exit(0);
    }

    private static HandsAnswer Answer(IUIAutomation automation, HandsAsk ask)
    {
        var look = _look;
        _look = null;
        try
        {
            if (ask.Window is { } id)
            {
                var window = WindowsScreen.Find(id);
                var controls = new List<IUIAutomationElement>();
                var seen = WindowsScreen.Read(automation, window, ask.MaxNodes, controls, CancellationToken.None) with { StateId = Guid.NewGuid().ToString("N") };
                _look = new Look(seen.StateId, window, seen, controls);
                return new HandsAnswer(ask.Id, Seen: OpenLists.Once(seen));
            }
            return ask.Action is null ? new HandsAnswer(ask.Id) : Act(automation, look, ask);
        }
        catch (ProtocolException e)
        {
            return new HandsAnswer(ask.Id, Sent: ask.Action is null ? null : Dispatch.NotSent, Why: e.Code);
        }
    }

    private const int Checking = 0;
    private const int Sending = 1;
    private const int Dropped = 2;

    /// <summary>
    /// A press that opens a question can stay unanswered until the question is closed, and a program that is busy does not answer
    /// at all. So the action has a thread of its own, and is given up only while nothing has been sent.
    /// </summary>
    private static HandsAnswer Act(IUIAutomation automation, Look? look, HandsAsk ask)
    {
        var at = Place(ask.Ref ?? "");
        if (look is null || look.Id != ask.State || at < 0 || at >= look.Controls.Count) throw new ProtocolException("control_changed");
        var (stage, done, problem) = (Checking, new ManualResetEventSlim(), (Exception?)null);
        var input = new OwnInput();
        var whole = Whole(look, at);
        var worker = new Thread(() =>
        {
            try
            {
                Do(automation, look, at, whole, ask, input, () => Interlocked.CompareExchange(ref stage, Sending, Checking) == Checking);
            }
            catch (Exception e)
            {
                problem = e;
            }
            done.Set();
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        var until = Environment.TickCount64 + ask.DeadlineMs;
        while (!done.Wait(25))
        {
            var asking = !TopWindows.Usable(whole);
            if (!asking && Environment.TickCount64 < until) continue;
            // Whichever is first decides: this, and nothing is sent any more, or the action, and it is.
            if (Interlocked.CompareExchange(ref stage, Dropped, Checking) == Checking)
                return new HandsAnswer(ask.Id, Sent: Dispatch.NotSent, Why: asking ? "question_open" : "program_busy");
            // It has been taken, and the program now asks something. What came of it is read by the app.
            return new HandsAnswer(ask.Id, Sent: asking ? Dispatch.Sent : Dispatch.Unknown, Input: input.Last);
        }
        return problem switch
        {
            null => new HandsAnswer(ask.Id, Sent: Dispatch.Sent, Input: input.Last),
            ProtocolException refused => new HandsAnswer(ask.Id, Sent: Dispatch.NotSent, Why: refused.Code),
            _ when Volatile.Read(ref stage) != Sending => new HandsAnswer(ask.Id, Sent: Dispatch.NotSent, Why: "control_changed"),
            _ => new HandsAnswer(ask.Id, Sent: Dispatch.Unknown),
        };
    }

    private static void Do(IUIAutomation automation, Look look, int at, nint whole, HandsAsk ask, OwnInput input, Func<bool> send)
    {
        var (seen, control, action) = (look.Seen.Nodes[at], look.Controls[at], ask.Action!);
        Same(automation, look, seen, control, whole, moved: false);
        // As a person would: many programs take in what was typed only when the next control is entered. Pressing "Save" without
        // that can save what was there before, with the new words still on the screen.
        if (seen.Actions.Contains("focus"))
        {
            if (!TopWindows.InFront(look.Window.Handle)) throw new ProtocolException("window_behind");
            try
            {
                input.During(control.SetFocus);
            }
            catch (COMException)
            {
                // It says it can be entered and will not be. The action itself does not need it.
            }
            // Leaving the last control can change the window, or open a question about what was typed there.
            Same(automation, look, seen, control, whole, moved: true);
        }
        if (action == "focus") return;
        var use = Use(control, action, ask.Text);
        // Somebody has sat down since. Nothing is taken out of their hands.
        if (!input.OnlyOurs) throw new ProtocolException("human_takeover");
        if (!send()) return;
        if (action is "press" or "invoke") use();
        else input.During(use);
    }

    /// <summary>
    /// Entering a control or choosing a tab makes input of its own in some programs. Windows says when input last happened and
    /// not whose it was, so what falls within such a call, which takes a few milliseconds, is ours. Anything else is a person's.
    /// </summary>
    private sealed class OwnInput
    {
        private const int Most = 300;
        private const int Late = 50; // Windows notes input a moment after it is made.
        private readonly long _before = Presence.LastInput();
        private readonly List<(long From, long To)> _calls = [];

        public void During(Action call)
        {
            var from = Environment.TickCount64;
            try
            {
                call();
            }
            finally
            {
                lock (_calls) _calls.Add((from, Math.Min(Environment.TickCount64, from + Most) + Late));
            }
        }

        public bool OnlyOurs => Presence.LastInput() is var last && (last == _before || Ours(last));

        /// <summary>When Windows last noted input, if that was ours.</summary>
        public long? Last => Presence.LastInput() is var last && last != _before && Ours(last) ? last : null;

        private bool Ours(long at)
        {
            lock (_calls) return _calls.Exists(call => at - (uint)call.From is >= -16 && at <= (uint)call.To);
        }
    }

    /// <summary>The control itself, asked again a moment before it is used.</summary>
    private static void Same(IUIAutomation automation, Look look, NocaNode seen, IUIAutomationElement control, nint whole, bool moved)
    {
        if (!TopWindows.All().Exists(item => WindowsScreen.Id(item) == WindowsScreen.Id(look.Window))) throw new ProtocolException("window_gone");
        if (!TopWindows.Usable(whole)) throw new ProtocolException("question_open");
        if (seen.States.Contains(NocaNode.Behind)) throw new ProtocolException("question_open");
        var fresh = control.BuildUpdatedCache(WindowsScreen.Request(automation, TreeScope.TreeScope_Element));
        var now = WindowsScreen.Node(
            fresh, WindowsScreen.Value(fresh, Property.UIA_ControlTypePropertyId) as int? ?? 0, seen.Ref, seen.ParentRef, seen.Depth, behind: false);
        // Entering a field may tidy what it shows, and entering a tab or a choice may select it.
        var same = now.Role == seen.Role && now.Name == seen.Name && now.Protected == seen.Protected && now.Enabled == seen.Enabled
            && now.Actions.SequenceEqual(seen.Actions) && (moved || now.Value == seen.Value)
            && ((moved && MovesByFocus.Contains(seen.Role)) || now.States.SequenceEqual(seen.States));
        if (!same) throw new ProtocolException("control_changed");
    }

    /// <summary>Everything that can fail before the program is asked to do anything fails here.</summary>
    private static Action Use(IUIAutomationElement control, string action, string? text)
    {
        T? Find<T>(Pattern id) where T : class => control.GetCurrentPattern(id) as T;
        T Need<T>(Pattern id) where T : class => Find<T>(id) ?? throw new ProtocolException("action_unavailable");
        switch (action)
        {
            case "press" or "invoke" when control.CurrentNativeWindowHandle is var own && own != default && TopWindows.IsButton(own):
                return () =>
                {
                    if (!TopWindows.Click(own)) throw new ProtocolException("control_changed"); // It was never left there.
                };
            case "press" or "invoke":
                if (Find<IUIAutomationInvokePattern>(Pattern.UIA_InvokePatternId) is { } button) return button.Invoke;
                if (action == "invoke") throw new ProtocolException("action_unavailable");
                return Need<IUIAutomationTogglePattern>(Pattern.UIA_TogglePatternId).Toggle;
            case "select":
                return Need<IUIAutomationSelectionItemPattern>(Pattern.UIA_SelectionItemPatternId).Select;
            case "expand":
                return Need<IUIAutomationExpandCollapsePattern>(Pattern.UIA_ExpandCollapsePatternId).Expand;
            case "collapse":
                return Need<IUIAutomationExpandCollapsePattern>(Pattern.UIA_ExpandCollapsePatternId).Collapse;
            case "set_text":
                var field = Need<IUIAutomationValuePattern>(Pattern.UIA_ValuePatternId);
                return () =>
                {
                    var words = (BSTR)Marshal.StringToBSTR(text ?? "");
                    try
                    {
                        field.SetValue(words);
                    }
                    finally
                    {
                        PInvoke.SysFreeString(words);
                    }
                };
            case "set_value":
                var range = Need<IUIAutomationRangeValuePattern>(Pattern.UIA_RangeValuePatternId);
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    || !(number >= range.CurrentMinimum && number <= range.CurrentMaximum)) throw new ProtocolException("value_out_of_range");
                return () => range.SetValue(number);
            default:
                throw new ProtocolException("action_unknown");
        }
    }

    /// <summary>The window of its own that the control is in: the one looked at, or a question that belongs to it.</summary>
    private static nint Whole(Look look, int at)
    {
        for (var i = at; ; i = Place(look.Seen.Nodes[i].ParentRef!))
        {
            if (look.Controls[i].CurrentNativeWindowHandle is var handle && handle != default) return TopWindows.Whole(handle);
            if (look.Seen.Nodes[i].ParentRef is null) return look.Window.Handle;
        }
    }

    /// <summary>A node's reference is its place in the list, as <see cref="WindowsScreen"/> gives them out.</summary>
    private static int Place(string reference) =>
        reference.StartsWith('n') && int.TryParse(reference.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : -1;
}
