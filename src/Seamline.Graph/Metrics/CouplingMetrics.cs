using Seamline.Graph.Algorithms;
using Seamline.Graph.Model;

namespace Seamline.Graph.Metrics;

public sealed record ComponentMetrics(
    string Id,
    string Name,
    NodeKind Kind,
    int AfferentCoupling,
    int EfferentCoupling,
    double Instability,
    double Abstractness,
    double DistanceFromMainSequence,
    int Types,
    int AbstractTypes);

public sealed record TypeMetrics(string Id, string Name, int FanIn, int FanOut);

public sealed record MetricsDocument(
    string Schema,
    string SchemaVersion,
    string SnapshotId,
    IReadOnlyList<ComponentMetrics> Projects,
    IReadOnlyList<ComponentMetrics> Namespaces,
    IReadOnlyList<TypeMetrics> Types)
{
    public const string Version = "0.1.0";
}

public static class CouplingMetrics
{
    public static MetricsDocument Compute(ArchitectureGraph graph, string snapshotId) => new(
        $"urn:seamline:schema:metrics:{MetricsDocument.Version}",
        MetricsDocument.Version,
        snapshotId,
        Components(graph, NodeKind.Project),
        Components(graph, NodeKind.Namespace),
        TypeFans(graph));

    public static IReadOnlyList<ComponentMetrics> Components(ArchitectureGraph graph, NodeKind level)
    {
        var derived = Rollup.Derive(graph, Rollup.ToLevel(graph, level));
        var efferent = derived.GroupBy(d => d.Source).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var afferent = derived.GroupBy(d => d.Target).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var types = graph.Nodes.Where(Rollup.IsType)
            .GroupBy(t => graph.AncestorOrSelf(t, level)?.Id ?? string.Empty)
            .ToDictionary(g => g.Key, g => (Total: g.Count(), Abstract: g.Count(IsAbstract)), StringComparer.Ordinal);

        return [.. graph.Nodes
            .Where(n => n.Kind == level)
            .OrderBy(n => n.Name, StringComparer.Ordinal)
            .ThenBy(n => n.Id, StringComparer.Ordinal)
            .Select(n =>
            {
                var ce = efferent.GetValueOrDefault(n.Id);
                var ca = afferent.GetValueOrDefault(n.Id);
                var (total, abstracts) = types.GetValueOrDefault(n.Id);
                var instability = ca + ce == 0 ? 0 : (double)ce / (ca + ce);
                var abstractness = total == 0 ? 0 : (double)abstracts / total;
                return new ComponentMetrics(n.Id, n.Name, level, ca, ce, Round(instability), Round(abstractness), Round(Math.Abs(abstractness + instability - 1)), total, abstracts);
            })];
    }

    public static IReadOnlyList<TypeMetrics> TypeFans(ArchitectureGraph graph)
    {
        var derived = Rollup.Derive(graph, Rollup.ToTopLevelType(graph));
        var fanOut = derived.GroupBy(d => d.Source).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var fanIn = derived.GroupBy(d => d.Target).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        return [.. graph.Nodes
            .Where(n => Rollup.IsType(n) && (n.ParentId is null || !graph.TryGetNode(n.ParentId, out var parent) || !Rollup.IsType(parent)))
            .OrderBy(n => n.Key, StringComparer.Ordinal)
            .Select(n => new TypeMetrics(n.Id, n.Name, fanIn.GetValueOrDefault(n.Id), fanOut.GetValueOrDefault(n.Id)))];
    }

    private static bool IsAbstract(Node type) =>
        type.Kind == NodeKind.Interface || type.Attributes.GetValueOrDefault("isAbstract") is true;

    private static double Round(double value) => Math.Round(value, 4, MidpointRounding.ToEven);
}
