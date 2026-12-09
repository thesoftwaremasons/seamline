using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Graph.Serialization;

namespace Seamline.IntegrationTests;

public class DeterminismTests
{
    [Fact]
    public async Task Two_runs_produce_identical_graph_and_findings()
    {
        var first = await Serialize();
        var second = await Serialize();

        Assert.Equal(first.Graph, second.Graph);
        Assert.Equal(first.Findings, second.Findings);
    }

    [Fact]
    public async Task Graph_contains_no_absolute_paths()
    {
        var (graph, _) = await Serialize();

        Assert.DoesNotContain(Path.GetDirectoryName(Fixture.SampleApplication)!.Replace('\\', '/'), graph.Replace("\\\\", "/", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static async Task<(string Graph, string Findings)> Serialize()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        return (
            JsonSerializer.Serialize(GraphDocument.From(result.Graph, result.Snapshot), SeamlineJson.Options),
            JsonSerializer.Serialize(findings, SeamlineJson.Options));
    }
}
