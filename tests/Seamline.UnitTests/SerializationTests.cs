using System.Text.Json;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;

namespace Seamline.UnitTests;

public class SerializationTests
{
    private static string Serialize(ArchitectureGraph graph) => JsonSerializer.Serialize(
        GraphDocument.From(graph, new SnapshotInfo("s_1", "sha256:0", new AnalyzerInfo("seamline", "0.1.0"), [], ".")),
        SeamlineJson.Options);

    [Fact]
    public void Output_does_not_depend_on_insertion_order()
    {
        var first = new ArchitectureGraph();
        var a1 = TestGraphs.Type(first, "N", "A");
        var b1 = TestGraphs.Type(first, "M", "B");
        TestGraphs.Uses(first, a1, b1, 2);
        TestGraphs.Uses(first, a1, b1, 1);

        var second = new ArchitectureGraph();
        var b2 = TestGraphs.Type(second, "M", "B");
        var a2 = TestGraphs.Type(second, "N", "A");
        TestGraphs.Uses(second, a2, b2, 1);
        TestGraphs.Uses(second, a2, b2, 2);

        Assert.Equal(Serialize(first), Serialize(second));
    }

    [Fact]
    public void Enums_use_snake_case_wire_names()
    {
        var graph = new ArchitectureGraph();
        graph.AddNode(NodeKind.ExternalDependency, "nuget:Dapper", "Dapper");

        Assert.Contains("\"kind\": \"external_dependency\"", Serialize(graph), StringComparison.Ordinal);
    }
}
