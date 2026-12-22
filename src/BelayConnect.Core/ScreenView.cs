using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// What of a window leaves the computer. The clinic's egress rule first; then only what says something: unnamed layout, a
/// label that repeats its field's name, and states every control has are left out. Judging an action never uses this view.
/// </summary>
public static class ScreenView
{
    private static readonly HashSet<string> TellingStates =
        ["selected", "checked", "expanded", "collapsed", "disabled", "read_only", "pressed", "invalid", "required", "busy"];
    private static readonly HashSet<string> Labels = new(StringComparer.OrdinalIgnoreCase) { "text", "label", "static" };
    private static readonly HashSet<string> Rows = new(StringComparer.OrdinalIgnoreCase) { "dataitem", "row", "listitem", "treeitem", "cell", "list_item", "tree_item" };
    private const int RowSize = 12;

    private sealed record Item(NocaNode Node, NodeView View, Item? Parent)
    {
        public List<Item> Children { get; } = [];
        public string Words => $"{View.Name} {View.Value}";
    }

    public static (IReadOnlyList<NodeView> Views, bool Cut) Of(
        IReadOnlyList<NocaNode> nodes, EgressRule egress, int maxNodes, string? find)
    {
        var items = Items(nodes, egress);
        if (Words(find) is { Length: > 0 } words) items = Matching(items, words);
        var most = Math.Clamp(maxNodes, 1, egress.MaxNodes);
        return ([.. items.Take(most).Select(item => item.View)], items.Count > most);
    }

    /// <summary>What an action put on the screen: every line that was not there before, under the groups it is in.</summary>
    public static IReadOnlyList<NodeView> New(IReadOnlyList<NocaNode> before, IReadOnlyList<NocaNode> after, EgressRule egress)
    {
        var old = Items(before, egress).Select(Line).ToHashSet();
        return [.. WithGroups(Items(after, egress), item => !old.Contains(Line(item))).Take(egress.MaxNodes).Select(item => item.View)];

        static string Line(Item item)
        {
            var path = "";
            for (var parent = item.Parent; parent is not null; parent = parent.Parent) path += parent.View.Name + "\0";
            return $"{item.View.Role}\0{item.Words}\0{string.Join(',', item.View.States)}\0{path}";
        }
    }

    /// <summary>The few controls nearest to one that was not found, or found more than once.</summary>
    public static IReadOnlyList<NodeView> Like(IReadOnlyList<NocaNode> nodes, ControlLocator control, EgressRule egress)
    {
        var words = Words(control.Name);
        var items = Items(nodes, egress).Where(item => item.View.Actions.Count > 0).ToList();
        var near = items.Where(item => string.Equals(item.View.Name?.Trim(), control.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToHashSet();
        if (near.Count == 0)
            near = [.. items.Where(item => words.Any(word => item.Words.Contains(word, StringComparison.OrdinalIgnoreCase))).Take(8)];
        return [.. WithGroups(Items(nodes, egress), item => near.Any(other => other.Node.Ref == item.Node.Ref)).Take(24).Select(item => item.View)];
    }

    private static List<Item> Items(IReadOnlyList<NocaNode> nodes, EgressRule egress)
    {
        var kept = new Dictionary<string, Item?>();
        var fields = nodes.Where(node => node.Actions.Count > 0 && node.Name is not null)
            .Select(node => (Group(node), node.Name!.Trim())).ToHashSet();
        var items = new List<Item>();
        foreach (var node in nodes)
        {
            var parent = node.ParentRef is { } reference ? kept.GetValueOrDefault(reference) : null;
            var view = View(node, egress, parent is null ? 0 : parent.View.Depth + 1);
            // A row says which cells belong together, named or not. Anything else with no name cannot be asked for by one.
            var silent = !Rows.Contains(node.Role) && string.IsNullOrWhiteSpace(view.Name) && string.IsNullOrEmpty(view.Value) && !view.Withheld;
            var repeats = Labels.Contains(node.Role) && node.Actions.Count == 0 && node.Name is { } name
                && (string.IsNullOrEmpty(view.Value) || view.Value == view.Name) && fields.Contains((Group(node), name.Trim()));
            // Newer programs give a button's words once more, as a label inside it.
            repeats |= Labels.Contains(node.Role) && node.Actions.Count == 0 && parent is { Node.Actions.Count: > 0 }
                && !string.IsNullOrWhiteSpace(node.Name) && parent.Node.Name?.Trim() == node.Name.Trim();
            // The arrow of a list and the ends of a slider are how it is worked, not something to press.
            silent |= node.Role == "button" && parent is { Node.Role: "combobox" or "slider" or "scrollbar" };
            if (silent || repeats)
            {
                // What is inside an unnamed box belongs to the box around it.
                kept[node.Ref] = parent;
                continue;
            }
            var item = new Item(node, view, parent);
            parent?.Children.Add(item);
            kept[node.Ref] = item;
            items.Add(item);
        }
        return items;

        static string Group(NocaNode node) => node.ParentRef ?? "";
    }

    private static List<Item> Matching(List<Item> items, string[] words)
    {
        bool Holds(string text, bool all) => all
            ? words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase))
            : words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
        foreach (var all in new[] { true, false })
        {
            var hits = new HashSet<Item>();
            foreach (var siblings in items.GroupBy(item => item.Parent).Select(group => group.ToList()))
            {
                // Groups beside each other are not a row: only things with nothing inside them are.
                if (siblings.Count <= RowSize && siblings.TrueForAll(item => item.Children.Count == 0))
                {
                    // A row or a small group is read whole: a result without its unit and date is not an answer.
                    if (Holds(string.Join(' ', siblings.Select(item => item.Words).Append(siblings[0].Parent?.View.Name)), all)) hits.UnionWith(siblings);
                    continue;
                }
                for (var i = 0; i < siblings.Count; i++)
                    if (Holds(siblings[i].Words, all)) hits.UnionWith(siblings.Skip(i).TakeWhile((item, at) => at == 0 || (at < 5 && item.Children.Count == 0)));
            }
            if (hits.Count > 0) return WithGroups(items, hits.Contains);
        }
        return [];
    }

    private static List<Item> WithGroups(List<Item> items, Func<Item, bool> wanted)
    {
        var keep = new HashSet<Item>();
        foreach (var item in items.Where(wanted))
            for (var next = item; next is not null && keep.Add(next); next = next.Parent) { }
        return [.. items.Where(keep.Contains)];
    }

    private static string[] Words(string? text) =>
        text?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static NodeView View(NocaNode node, EgressRule egress, int depth)
    {
        // Signing in is the person's own: nothing there can be used, so nothing is offered.
        var signIn = node.Protected || (node.Name is { } said && Sensitivity.IsSignIn(said));
        var withheld = signIn || (node.Name is { } name && egress.WithheldNames.Any(item => name.Contains(item, StringComparison.OrdinalIgnoreCase)));
        var value = withheld || !egress.Values ? null : node.Value ?? node.Text;
        // With values off, only what names a control leaves; a label's text can itself be a result or a patient.
        var labels = egress.Values || node.Actions.Count > 0;
        var states = node.States.Where(TellingStates.Contains).ToList();
        // All of a window is off while the program asks something in front of it. That is said once, by the question itself.
        if (!node.Enabled && !node.States.Contains(NocaNode.Behind) && !states.Contains("disabled")) states.Add("disabled");
        return new NodeView(
            node.Role, labels && node.Name is { } label ? Cut(label, egress.MaxTextLength) : null,
            value is null ? null : Cut(value, egress.MaxTextLength), signIn ? [] : node.Actions, states, depth, withheld);
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most];
}
