using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class ArchitectureGraphTests
{
    [Fact]
    public void Node_ids_are_stable_and_derived_from_kind_and_key()
    {
        var id = StableId.ForNode(NodeKind.Class, "Shop|T:Shop.Order");

        Assert.Equal(id, StableId.ForNode(NodeKind.Class, "Shop|T:Shop.Order"));
        Assert.NotEqual(id, StableId.ForNode(NodeKind.Interface, "Shop|T:Shop.Order"));
        Assert.Matches("^n_[0-9a-f]{16}$", id);
    }

    [Fact]
    public void Adding_the_same_node_twice_returns_the_existing_node()
    {
        var graph = new ArchitectureGraph();

        var first = graph.AddNode(NodeKind.Class, "k", "A");
        var second = graph.AddNode(NodeKind.Class, "k", "A");

        Assert.Same(first, second);
        Assert.Single(graph.Nodes);
    }

    [Fact]
    public void Repeated_sites_become_occurrences_of_one_edge()
    {
        var graph = new ArchitectureGraph();
        var a = TestGraphs.Type(graph, "N", "A");
        var b = TestGraphs.Type(graph, "N", "B");

        TestGraphs.Uses(graph, a, b, line: 3);
        TestGraphs.Uses(graph, a, b, line: 9);
        var edge = TestGraphs.Uses(graph, a, b, line: 9);

        Assert.Single(graph.Edges);
        Assert.Equal(2, edge.Weight);
        Assert.Equal(Confidence.Certain, edge.Confidence);
    }

    [Fact]
    public void Ancestor_lookup_walks_containment()
    {
        var graph = new ArchitectureGraph();
        var type = TestGraphs.Type(graph, "N", "A");

        var project = graph.AncestorOrSelf(type, NodeKind.Project);

        Assert.Equal("App", project?.Name);
    }
}
