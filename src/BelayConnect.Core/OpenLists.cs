namespace BelayConnect.Core;

/// <summary>
/// Newer programs report an open drop-down list twice: in its field, and as a small window of its own with no name. A person
/// sees one list. The copy is left out, or every choice in it would be one of two and none could be made.
/// </summary>
public static class OpenLists
{
    public static NocaSnapshot Once(NocaSnapshot seen)
    {
        var nodes = seen.Nodes;
        var open = nodes.Where(node => Is(node, "combobox") && node.States.Contains("expanded")).ToList();
        if (open.Count == 0) return seen;
        var byRef = nodes.ToDictionary(node => node.Ref);
        var copies = new HashSet<string>();
        foreach (var box in nodes.Where(node => Is(node, "window") && node.ParentRef is not null && string.IsNullOrWhiteSpace(node.Name)))
        {
            // The window holds as much of the list as fits, in the list's own order. Anything else in it, and it is something else.
            var shown = Items(box, nodes, byRef);
            if (shown.Length > 0 && !shown.Any(string.IsNullOrWhiteSpace) && OnlyAList(box, nodes, byRef) && open.Exists(field => !Inside(field, box, byRef) && Holds(Items(field, nodes, byRef), shown))) copies.Add(box.Ref);
        }
        return copies.Count == 0 ? seen : seen with { Nodes = [.. nodes.Where(node => !copies.Contains(node.Ref) && !copies.Any(copy => Inside(node, byRef[copy], byRef)))] };
    }

    /// <summary>A question with a button, or words beside the list, is no copy of anything and stays.</summary>
    private static bool OnlyAList(NocaNode box, IReadOnlyList<NocaNode> nodes, Dictionary<string, NocaNode> byRef)
    {
        return nodes.Where(node => Inside(node, box, byRef)).All(node => Is(node, "list") || Is(node, "list_item") || Is(node, "listitem") || Is(node, "scrollbar")
            || InA(node, "scrollbar") || (Is(node, "text") && (InA(node, "list_item") || InA(node, "listitem"))) || (Is(node, "image") && InA(node, "list_item")));

        bool InA(NocaNode node, string role)
        {
            for (var i = 0; i < 64 && node.ParentRef is { } parent && byRef.TryGetValue(parent, out var next); i++, node = next)
                if (Is(next, role)) return true;
            return false;
        }
    }

    private static string[] Items(NocaNode of, IReadOnlyList<NocaNode> nodes, Dictionary<string, NocaNode> byRef) =>
        [.. nodes.Where(node => (Is(node, "list_item") || Is(node, "listitem")) && Inside(node, of, byRef)).Select(node => node.Name ?? "")];

    private static bool Holds(string[] all, string[] some) =>
        Enumerable.Range(0, Math.Max(0, all.Length - some.Length + 1)).Any(from => all.AsSpan(from, some.Length).SequenceEqual(some));

    private static bool Inside(NocaNode node, NocaNode of, Dictionary<string, NocaNode> byRef)
    {
        for (var i = 0; i < 64 && node.ParentRef is { } parent && byRef.TryGetValue(parent, out var next); i++, node = next)
            if (next.Ref == of.Ref) return true;
        return false;
    }

    private static bool Is(NocaNode node, string role) => string.Equals(node.Role, role, StringComparison.OrdinalIgnoreCase);
}
