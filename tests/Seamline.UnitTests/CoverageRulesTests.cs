using Seamline.Findings.Rules;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class CoverageRulesTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void Unresolved_references_in_test_projects_are_not_reported(bool isTest, int expected)
    {
        var graph = new ArchitectureGraph();
        var caller = TestGraphs.Operation(graph, "App", "App.Service", "Run");
        graph.FindByKey(NodeKind.Project, "proj:App")!.Attributes["isTest"] = isTest;
        var missing = graph.AddNode(NodeKind.UnresolvedSymbol, "unresolved:Missing.Call", "Missing.Call");
        TestGraphs.Calls(graph, caller, missing, 1).Resolution = Resolution.Unresolved;
        var coverage = new Coverage("s_test", "safe", new ProjectCoverage(1, 1, []), new DocumentCoverage(1, 1, 0), 0, new ReferenceCoverage(1, 0, 0, 1, new Dictionary<string, int>()), []);

        var findings = new CoverageRules(coverage).Evaluate(graph).Where(f => f.RuleId == "SL-COV-002");

        Assert.Equal(expected, findings.Count());
    }
}
