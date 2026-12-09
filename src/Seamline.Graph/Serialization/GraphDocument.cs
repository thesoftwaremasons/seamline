using Seamline.Graph.Model;

namespace Seamline.Graph.Serialization;

public sealed record AnalyzerInfo(string Name, string Version);

public sealed record SnapshotInfo(string Id, string InputHash, AnalyzerInfo Analyzer, IReadOnlyList<AnalyzerInfo> Adapters, string Root);

public sealed record GraphDocument(
    string Schema,
    string SchemaVersion,
    SnapshotInfo Snapshot,
    IReadOnlyList<Node> Nodes,
    IReadOnlyList<Edge> Edges,
    IReadOnlyList<Evidence> Evidence)
{
    public const string Version = "0.1.0";

    public static GraphDocument From(ArchitectureGraph graph, SnapshotInfo snapshot) => new(
        $"urn:seamline:schema:graph:{Version}",
        Version,
        snapshot,
        [.. graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal)],
        [.. graph.Edges.OrderBy(e => e.Id, StringComparer.Ordinal).Select(Normalize)],
        [.. graph.Evidence.OrderBy(e => e.Id, StringComparer.Ordinal)]);

    private static Edge Normalize(Edge edge)
    {
        edge.Occurrences.Sort(static (a, b) =>
        {
            var byFile = string.CompareOrdinal(a.Location?.File, b.Location?.File);
            if (byFile != 0)
            {
                return byFile;
            }

            var byLine = (a.Location?.StartLine ?? 0).CompareTo(b.Location?.StartLine ?? 0);
            if (byLine != 0)
            {
                return byLine;
            }

            var byColumn = (a.Location?.StartColumn ?? 0).CompareTo(b.Location?.StartColumn ?? 0);
            return byColumn != 0 ? byColumn : string.CompareOrdinal(a.Evidence, b.Evidence);
        });
        return edge;
    }
}
