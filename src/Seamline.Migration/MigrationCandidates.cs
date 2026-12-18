using Seamline.Graph.Model;

namespace Seamline.Migration;

public static class MigrationCandidates
{
    public static IReadOnlyList<string> Projects(ArchitectureGraph graph)
    {
        var hosts = graph.Nodes
            .Where(n => n.Attributes.GetValueOrDefault("isCompositionRoot") is true)
            .Select(n => graph.AncestorOrSelf(n, NodeKind.Project)?.Id)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var withTypes = graph.Nodes
            .Where(n => n.Kind is NodeKind.Class or NodeKind.Interface)
            .Select(n => graph.AncestorOrSelf(n, NodeKind.Project)?.Id)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        return [.. graph.Nodes
            .Where(n => n.Kind == NodeKind.Project && n.Attributes.GetValueOrDefault("isTest") is not true && !hosts.Contains(n.Id) && withTypes.Contains(n.Id))
            .Select(n => n.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }
}
