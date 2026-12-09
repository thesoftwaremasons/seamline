using Seamline.Graph.Metrics;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class CouplingMetricsTests
{
    [Fact]
    public void Computes_instability_and_abstractness_per_namespace()
    {
        var graph = new ArchitectureGraph();
        var service = TestGraphs.Type(graph, "App.Core", "Service");
        var contract = graph.AddNode(NodeKind.Interface, "App|T:App.Core.IContract", "IContract", service.ParentId);
        var controller = TestGraphs.Type(graph, "App.Web", "Controller");
        var helper = TestGraphs.Type(graph, "App.Util", "Helper");
        TestGraphs.Uses(graph, controller, contract);
        TestGraphs.Uses(graph, controller, service, 2);
        TestGraphs.Uses(graph, service, helper);

        var metrics = CouplingMetrics.Components(graph, NodeKind.Namespace).ToDictionary(m => m.Name);

        Assert.Equal((1, 1, 0.5, 0.5), (metrics["App.Core"].AfferentCoupling, metrics["App.Core"].EfferentCoupling, metrics["App.Core"].Instability, metrics["App.Core"].Abstractness));
        Assert.Equal(1.0, metrics["App.Web"].Instability);
        Assert.Equal(0.0, metrics["App.Util"].Instability);
        Assert.Equal(1.0, metrics["App.Util"].DistanceFromMainSequence);
    }

    [Fact]
    public void Counts_distinct_types_for_fan_in_and_fan_out()
    {
        var graph = new ArchitectureGraph();
        var a = TestGraphs.Type(graph, "N", "A");
        var b = TestGraphs.Type(graph, "N", "B");
        var c = TestGraphs.Type(graph, "N", "C");
        TestGraphs.Uses(graph, a, c, 1);
        TestGraphs.Uses(graph, a, c, 2);
        TestGraphs.Uses(graph, b, c);

        var fans = CouplingMetrics.TypeFans(graph).ToDictionary(t => t.Name);

        Assert.Equal(2, fans["C"].FanIn);
        Assert.Equal(1, fans["A"].FanOut);
    }
}
