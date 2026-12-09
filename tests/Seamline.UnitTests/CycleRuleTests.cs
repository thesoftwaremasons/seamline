using Seamline.Findings;
using Seamline.Findings.Rules;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class CycleRuleTests
{
    [Fact]
    public void Reports_a_namespace_cycle_with_its_evidence()
    {
        var graph = new ArchitectureGraph();
        var order = TestGraphs.Type(graph, "Orders.Domain", "Order");
        var service = TestGraphs.Type(graph, "Orders.Application", "OrderService");
        TestGraphs.Uses(graph, order, service, line: 4);
        TestGraphs.Uses(graph, service, order, line: 7);

        var finding = Assert.Single(CycleRule.Namespaces.Evaluate(graph));

        Assert.Equal("SL-CYCLE-001", finding.RuleId);
        Assert.Equal(Severity.Major, finding.Severity);
        Assert.Equal(Confidence.Certain, finding.Confidence);
        Assert.Equal(2, finding.Subjects.Nodes.Count);
        Assert.Equal(2, finding.Evidence.Count);
        Assert.Contains("Orders.Domain", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ignores_cycles_between_a_type_and_its_nested_types()
    {
        var graph = new ArchitectureGraph();
        var outer = TestGraphs.Type(graph, "N", "Outer");
        var nested = graph.AddNode(NodeKind.Class, "App|T:N.Outer.Inner", "Inner", outer.Id);
        TestGraphs.Uses(graph, outer, nested);
        TestGraphs.Uses(graph, nested, outer);

        Assert.Empty(CycleRule.Types.Evaluate(graph));
    }

    [Fact]
    public void Finding_ids_do_not_depend_on_discovery_order()
    {
        Assert.Equal(StableId.ForFinding("R", ["b", "a"]), StableId.ForFinding("R", ["a", "b"]));
    }
}
