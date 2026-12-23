using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// What Belay must leave alone: the clinic's list, and the list of the person at this computer. Both count, and a block always
/// wins over what is allowed. Applied here, before anything is sent to Belay or asked of the controller.
/// </summary>
public static class Blocks
{
    public const string Program = "program";
    public const string Words = "words";
    private const int Most = 100;
    private static readonly HashSet<string> Rows = new(StringComparer.OrdinalIgnoreCase) { "row", "dataitem", "listitem", "treeitem", "list_item", "tree_item" };

    /// <summary>A list as the person here gave it. Words of one letter would block nearly everything by accident.</summary>
    public static IReadOnlyList<Block> Checked(IReadOnlyList<Block>? blocks)
    {
        if (blocks is null || blocks.Count > Most) throw new ProtocolException("malformed");
        var clean = blocks.Select(block => block with { Text = Plain(block.Text) }).Distinct().ToList();
        return clean.TrueForAll(block => block.Kind is Program or Words && block.Text.Length is >= 2 and <= 120) ? clean : throw new ProtocolException("malformed");
    }

    public static EndpointPolicy? With(EndpointPolicy? clinic, IReadOnlyList<Block> here) =>
        clinic is null ? null : clinic with { Blocked = [.. clinic.Blocked ?? [], .. here] };

    /// <summary>A kind this version does not know cannot be honoured, so nothing is used until it can.</summary>
    public static bool HasProgram(EndpointPolicy policy, string executableName) => (policy.Blocked ?? []).Any(block => block.Kind switch
    {
        Program => string.Equals(Plain(block.Text), executableName, StringComparison.OrdinalIgnoreCase),
        Words => false,
        _ => true,
    });

    public static bool HasWords(EndpointPolicy policy, params string?[] texts) => (policy.Blocked ?? []).Any(block =>
        block.Kind == Words && texts.Any(text => text is not null && Plain(text).Contains(Plain(block.Text), StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Every part of a window under a blocked name, with all that is inside it. In a table the words are often only in one cell,
    /// so the whole row goes: the amount beside "Payroll" is what was meant.
    /// </summary>
    public static IReadOnlySet<string> In(EndpointPolicy policy, IReadOnlyList<NocaNode> nodes)
    {
        var blocked = new HashSet<string>();
        if (policy.Blocked is not { Count: > 0 }) return blocked;
        var known = nodes.ToDictionary(node => node.Ref);
        foreach (var node in nodes)
        {
            var row = Row(node, known);
            // What somebody typed into a field does not name the field. What a table or a label says does.
            var says = row is not null || node.Actions.Count == 0;
            if (HasWords(policy, node.Name, says ? node.Value : null, says ? node.Text : null)) blocked.Add((row ?? node).Ref);
        }
        // A window is listed from the outside in, so what holds a control has been judged before it.
        foreach (var node in nodes)
            if (node.ParentRef is { } parent && blocked.Contains(parent)) blocked.Add(node.Ref);
        return blocked;
    }

    public static IReadOnlyList<NocaNode> Without(EndpointPolicy policy, IReadOnlyList<NocaNode> nodes)
    {
        var blocked = In(policy, nodes);
        return blocked.Count == 0 ? nodes : [.. nodes.Where(node => !blocked.Contains(node.Ref))];
    }

    private static NocaNode? Row(NocaNode node, Dictionary<string, NocaNode> known)
    {
        for (var next = node; next is not null; next = next.ParentRef is { } parent ? known.GetValueOrDefault(parent) : null)
            if (Rows.Contains(next.Role)) return next;
        return null;
    }

    internal static string Plain(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
