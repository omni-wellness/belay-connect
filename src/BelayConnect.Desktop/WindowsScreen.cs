using System.Runtime.InteropServices;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Property = Windows.Win32.UI.Accessibility.UIA_PROPERTY_ID;

namespace BelayConnect.Desktop;

/// <summary>
/// Reads a window through Windows UI Automation in one request, by the same native interface and with the same names for
/// roles and actions as the controller, so a control means the same to both. (.NET's own older wrapper names some controls
/// differently.) The window's title bar is not part of the program and is left out: Belay never closes or moves a window.
/// </summary>
public sealed class WindowsScreen(Presence presence) : IScreen
{
    private const int TitleBar = 50037;
    private static readonly Dictionary<int, string> Roles = new()
    {
        [50000] = "button", [50002] = "checkbox", [50003] = "combobox", [50004] = "textbox", [50005] = "link", [50006] = "image", [50007] = "list_item",
        [50008] = "list", [50009] = "menu", [50010] = "menu_bar", [50011] = "menu_item", [50012] = "progressbar", [50013] = "radio_button",
        [50014] = "scrollbar", [50015] = "slider", [50016] = "spinbutton", [50018] = "tab_list", [50019] = "tab", [50020] = "text", [50021] = "toolbar",
        [50023] = "tree", [50024] = "tree_item", [50026] = "group", [50028] = "grid", [50029] = "cell", [50030] = "document", [50032] = "window",
        [50033] = "pane", [50036] = "table",
    };

    private static readonly Property[] Wanted =
    [
        Property.UIA_NamePropertyId, Property.UIA_ControlTypePropertyId, Property.UIA_IsPasswordPropertyId, Property.UIA_IsEnabledPropertyId,
        Property.UIA_IsKeyboardFocusablePropertyId, Property.UIA_IsInvokePatternAvailablePropertyId, Property.UIA_IsValuePatternAvailablePropertyId,
        Property.UIA_IsSelectionItemPatternAvailablePropertyId, Property.UIA_IsExpandCollapsePatternAvailablePropertyId,
        Property.UIA_IsTogglePatternAvailablePropertyId, Property.UIA_IsRangeValuePatternAvailablePropertyId, Property.UIA_ValueValuePropertyId,
        Property.UIA_ValueIsReadOnlyPropertyId, Property.UIA_RangeValueValuePropertyId, Property.UIA_SelectionItemIsSelectedPropertyId,
        Property.UIA_ExpandCollapseExpandCollapseStatePropertyId, Property.UIA_ToggleToggleStatePropertyId,
    ];

    internal static IUIAutomation Automation() => (IUIAutomation)new CUIAutomation();

    public Task<IReadOnlyList<NocaWindow>> WindowsAsync(CancellationToken ct) => Task.Run<IReadOnlyList<NocaWindow>>(() =>
    {
        var automation = Automation();
        var active = TopWindows.Foreground();
        var found = new List<NocaWindow>();
        foreach (var window in TopWindows.All())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Asked of Windows the way the controller asks, so the two descriptions can be compared.
                var element = automation.ElementFromHandle((HWND)window.Handle);
                var box = element.CurrentBoundingRectangle;
                found.Add(new NocaWindow(
                    Id(window), window.ProcessId, element.CurrentName.ToString() ?? "", window.Handle == active, false,
                    NocaClient.Rectangle(box.left, box.top, box.right - box.left, box.bottom - box.top)));
            }
            catch (COMException)
            {
                // Closed while it was being asked.
            }
        }
        return found;
    }, ct);

    /// <summary>The handle with its process, so a handle given to another window later is another id.</summary>
    private static string Id(TopWindow window) => $"w{window.Handle:x}.{window.ProcessId}.{window.Started:x}";

    public Task<NocaSnapshot> ReadAsync(string windowId, int maxNodes, CancellationToken ct) => Task.Run(() =>
    {
        var window = TopWindows.All().Find(item => Id(item) == windowId) ?? throw new ProtocolException("window_gone");
        try
        {
            var automation = Automation();
            var everything = automation.CreateCacheRequest();
            foreach (var property in Wanted) everything.AddProperty(property);
            everything.TreeScope = TreeScope.TreeScope_Subtree;
            everything.TreeFilter = automation.ControlViewCondition;
            everything.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
            var root = automation.ElementFromHandleBuildCache((HWND)window.Handle, everything);
            var nodes = new List<NocaNode>();
            var whole = Walk(root, null, 0, nodes, maxNodes, ct);
            return new NocaSnapshot(windowId, nodes, !whole);
        }
        catch (COMException)
        {
            throw new ProtocolException("window_gone");
        }
    }, ct);

    public Task FrontAsync(string windowId, CancellationToken ct) => Task.Run(() =>
    {
        var window = TopWindows.All().Find(item => Id(item) == windowId) ?? throw new ProtocolException("window_gone");
        if (TopWindows.Foreground() == window.Handle) return;
        var front = false;
        presence.Mine(() => front = TopWindows.Front(window.Handle));
        // From behind, the action would bring it forward by a key press of its own and be taken for a person's.
        if (!front) throw new ProtocolException("window_behind");
    }, ct);

    /// <summary>False when there was more than <paramref name="most"/>: the caller then judges nothing by it.</summary>
    private static bool Walk(IUIAutomationElement element, string? parent, int depth, List<NocaNode> nodes, int most, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = Value(element, Property.UIA_ControlTypePropertyId) as int? ?? 0;
        if (type == TitleBar) return true;
        if (nodes.Count >= most || depth > 60) return false;
        var reference = "n" + nodes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        nodes.Add(Node(element, type, reference, parent, depth));
        // Null, not empty, for a control with nothing in it.
        if (element.GetCachedChildren() is not { } children) return true;
        for (var i = 0; i < children.Length; i++)
        {
            var child = children.GetElement(i);
            if (!Walk(child, reference, depth + 1, nodes, most, ct)) return false;
            Marshal.ReleaseComObject(child);
        }
        return true;
    }

    private static NocaNode Node(IUIAutomationElement element, int type, string reference, string? parent, int depth)
    {
        bool Is(Property property, object expected) => expected.Equals(Value(element, property));
        // Unknown counts as a password: it is then withheld and refused, never shown.
        var secret = !Is(Property.UIA_IsPasswordPropertyId, false);
        var valued = Is(Property.UIA_IsValuePatternAvailablePropertyId, true);
        var ranged = Is(Property.UIA_IsRangeValuePatternAvailablePropertyId, true);
        var fixedValue = !valued || !Is(Property.UIA_ValueIsReadOnlyPropertyId, false);
        var (actions, states) = (new List<string>(), new List<string>());
        if (Is(Property.UIA_IsKeyboardFocusablePropertyId, true)) actions.Add("focus");
        if (Is(Property.UIA_IsInvokePatternAvailablePropertyId, true)) actions.AddRange(["press", "invoke"]);
        if (valued && !fixedValue && !secret) actions.Add("set_text");
        if (ranged) actions.Add("set_value");
        if (Is(Property.UIA_IsSelectionItemPatternAvailablePropertyId, true)) actions.Add("select");
        if (Is(Property.UIA_IsTogglePatternAvailablePropertyId, true) && !actions.Contains("press")) actions.Add("press");
        if (Is(Property.UIA_IsExpandCollapsePatternAvailablePropertyId, true))
        {
            actions.AddRange(["expand", "collapse"]);
            if (Is(Property.UIA_ExpandCollapseExpandCollapseStatePropertyId, 0)) states.Add("collapsed");
            if (Is(Property.UIA_ExpandCollapseExpandCollapseStatePropertyId, 1)) states.Add("expanded");
        }
        if (Is(Property.UIA_SelectionItemIsSelectedPropertyId, true)) states.Add("selected");
        if (Is(Property.UIA_IsTogglePatternAvailablePropertyId, true) && Is(Property.UIA_ToggleToggleStatePropertyId, 1)) states.Add("checked");
        if (valued && fixedValue) states.Add("read_only");
        var value = secret ? null : Value(element, valued ? Property.UIA_ValueValuePropertyId : Property.UIA_RangeValueValuePropertyId) switch
        {
            string text when valued => text,
            double number when ranged => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
        return new NocaNode(
            reference, parent, Roles.GetValueOrDefault(type, "unknown"), Value(element, Property.UIA_NamePropertyId) as string, value, null, secret,
            Is(Property.UIA_IsEnabledPropertyId, true), actions, states, depth);
    }

    /// <summary>What the program itself answers. A property it does not support comes back as an object that equals nothing here.</summary>
    private static object? Value(IUIAutomationElement element, Property property) => element.GetCachedPropertyValueEx(property, false);
}
