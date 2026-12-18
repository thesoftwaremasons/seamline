using Seamline.Analysis.DotNet;
using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.IntegrationTests;

public static class Fixture
{
    public static string SampleApplication { get; } = Path.Combine(RepositoryRoot(), "fixtures", "SampleApplication", "SampleApplication.slnx");

    public static string Traces { get; } = Path.Combine(RepositoryRoot(), "fixtures", "traces", "shop.otlp.json");

    public static async Task<(AnalysisResult Result, FindingsDocument Findings)> AnalyzeAsync(AnalysisMode mode)
    {
        var result = await DotNetAnalyzer.AnalyzeAsync(SampleApplication, mode, TestContext.Current.CancellationToken);
        return (result, FindingsDocument.Evaluate(result.Graph, result.Coverage));
    }

    public static Node Node(this ArchitectureGraph graph, string name) =>
        graph.Nodes.Single(n => n.Name == name && n.Kind != NodeKind.UnresolvedSymbol);

    public static IEnumerable<Edge> From(this ArchitectureGraph graph, string source, EdgeKind kind) =>
        graph.Edges.Where(e => e.Kind == kind && e.Source == graph.Node(source).Id);

    public static Edge Edge(this ArchitectureGraph graph, string source, EdgeKind kind, string target) =>
        graph.From(source, kind).Single(e => graph.GetNode(e.Target).Name == target);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Seamline.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
