using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>Controls by what a person sees of them.</summary>
public static class Controls
{
    public static List<NocaNode> Find(IReadOnlyList<NocaNode> nodes, ControlLocator locator)
    {
        var byRef = nodes.ToDictionary(node => node.Ref);
        return [.. nodes.Where(node =>
            (locator.Role == "any" || string.Equals(node.Role, locator.Role, StringComparison.OrdinalIgnoreCase)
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
}
