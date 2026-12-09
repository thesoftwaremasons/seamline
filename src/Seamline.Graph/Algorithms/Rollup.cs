using Seamline.Graph.Model;

namespace Seamline.Graph.Algorithms;

public sealed record DerivedEdge(string Source, string Target, IReadOnlyList<Edge> Underlying)
{
    public Confidence Confidence => Underlying.Max(e => e.Confidence);
}

public static class Rollup
{
    private static readonly HashSet<EdgeKind> StructuralKinds =
        [EdgeKind.References, EdgeKind.Inherits, EdgeKind.Implements, EdgeKind.Calls];

    public static bool IsType(Node node) => node.Kind is NodeKind.Class or NodeKind.Interface;

    public static Func<Node, Node?> ToLevel(ArchitectureGraph graph, NodeKind level) =>
        node => graph.AncestorOrSelf(node, level);

    public static Func<Node, Node?> ToTopLevelType(ArchitectureGraph graph) =>
        node => graph.Ancestors(node).Prepend(node).LastOrDefault(IsType);

    public static IReadOnlyList<DerivedEdge> Derive(ArchitectureGraph graph, Func<Node, Node?> map, Func<Edge, bool>? include = null)
    {
        var mapped = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Map(string nodeId)
        {
            if (!mapped.TryGetValue(nodeId, out var result))
            {
                result = graph.TryGetNode(nodeId, out var node) ? map(node)?.Id : null;
                mapped[nodeId] = result;
            }

            return result;
        }

        var grouped = new Dictionary<(string, string), List<Edge>>();
        foreach (var edge in graph.Edges)
        {
            if (edge.Resolution != Resolution.Resolved || !(include?.Invoke(edge) ?? StructuralKinds.Contains(edge.Kind)))
            {
                continue;
            }

            var source = Map(edge.Source);
            var target = Map(edge.Target);
            if (source is null || target is null || source == target)
            {
                continue;
            }

            if (!grouped.TryGetValue((source, target), out var list))
            {
                grouped[(source, target)] = list = [];
            }

            list.Add(edge);
        }

        return [.. grouped
            .OrderBy(g => g.Key.Item1, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Item2, StringComparer.Ordinal)
            .Select(g => new DerivedEdge(g.Key.Item1, g.Key.Item2, [.. g.Value.OrderBy(e => e.Id, StringComparer.Ordinal)]))];
    }

    public static CompactGraph ToCompact(IReadOnlyList<DerivedEdge> derived) =>
        CompactGraph.Build(
            derived.SelectMany(d => new[] { d.Source, d.Target }),
            derived.Select(d => (d.Source, d.Target)));
}
