using Seamline.Drift;
using Seamline.Findings;
using Seamline.Findings.Rules;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class DriftAnalyzerTests
{
    private static readonly Coverage Coverage = new("s", "safe", new ProjectCoverage(2, 2, []), new DocumentCoverage(2, 2, 0), 0, new ReferenceCoverage(10, 9, 0, 1, new Dictionary<string, int>()), []);

    [Fact]
    public void Same_graph_has_no_drift()
    {
        var report = Compare(Base(), Base());

        Assert.False(report.Summary.HasStructuralDrift);
        Assert.Empty(report.AddedDependencies);
        Assert.Empty(report.AddedElements);
    }

    [Fact]
    public void Reports_new_dependencies_types_and_cycles()
    {
        var after = Base();
        var order = after.FindByKey(NodeKind.Class, "Sales|T:Sales.Order")!;
        var stock = after.FindByKey(NodeKind.Class, "Stock|T:Stock.Item")!;
        var audit = Type(after, "Stock", "Stock.Audit");
        TestGraphs.Uses(after, stock, order, 7);

        var report = Compare(Base(), after);

        Assert.Equal(1, report.Summary.ProjectDependenciesAdded);
        Assert.Contains(new DependencyChange("project", "Stock", "Sales", 1), report.AddedDependencies);
        Assert.Contains(report.AddedElements, e => e.Name == audit.Name && e.Kind == NodeKind.Class);
        Assert.True(report.Summary.CyclesAdded >= 1);
        Assert.Contains(report.NewFindings, f => f.RuleId == "SL-CYCLE-003" || f.RuleId == "SL-CYCLE-001" || f.RuleId == "SL-CYCLE-002");
        Assert.True(report.Summary.HasStructuralDrift);
    }

    [Fact]
    public void Reports_removed_dependencies_and_resolved_findings()
    {
        var before = Base();
        var order = before.FindByKey(NodeKind.Class, "Sales|T:Sales.Order")!;
        var stock = before.FindByKey(NodeKind.Class, "Stock|T:Stock.Item")!;
        TestGraphs.Uses(before, stock, order, 7);

        var report = Compare(before, Base());

        Assert.Contains(report.RemovedDependencies, d => d.Source == "Stock" && d.Target == "Sales");
        Assert.NotEmpty(report.ResolvedFindings);
        Assert.Empty(report.NewFindings);
        Assert.False(report.Summary.HasStructuralDrift);
    }

    [Fact]
    public void Reports_new_table_access_per_project()
    {
        var after = Base();
        var table = after.AddNode(NodeKind.Table, "table:orders", "orders");
        var method = after.AddNode(NodeKind.Method, "Stock|M:Stock.Item.Save", "Item.Save", after.FindByKey(NodeKind.Class, "Stock|T:Stock.Item")!.Id, "method");
        after.AddOccurrence(method.Id, EdgeKind.Writes, table.Id, TestGraphs.EvidenceAt("i.cs", 3, "w"));

        var report = Compare(Base(), after);

        Assert.Equal([new TableAccessChange("Stock", "orders", "writes")], report.AddedTableAccess);
        Assert.Contains(report.AddedElements, e => e.Kind == NodeKind.Table);
    }

    [Fact]
    public void Warns_when_modes_or_resolution_differ()
    {
        var trusted = Coverage with { Mode = "trusted", References = Coverage.References with { Resolved = 5 } };

        var report = DriftAnalyzer.Compare(State("s_1", Base(), Coverage), State("s_2", Base(), trusted));

        Assert.Equal(2, report.Notes.Count);
        Assert.Equal(-0.4, report.Summary.ResolvedRatioChange, 4);
    }

    private static DriftReport Compare(ArchitectureGraph before, ArchitectureGraph after) =>
        DriftAnalyzer.Compare(State("s_1", before, Coverage), State("s_2", after, Coverage));

    private static SnapshotState State(string id, ArchitectureGraph graph, Coverage coverage)
    {
        var findings = new IRule[] { CycleRule.Projects, CycleRule.Namespaces, CycleRule.Types }.SelectMany(r => r.Evaluate(graph)).ToList();
        return new SnapshotState(id, "App.sln", null, graph, findings, coverage);
    }

    private static ArchitectureGraph Base()
    {
        var graph = new ArchitectureGraph();
        var order = Type(graph, "Sales", "Sales.Order");
        var item = Type(graph, "Stock", "Stock.Item");
        TestGraphs.Uses(graph, order, item, 1);
        return graph;
    }

    private static Node Type(ArchitectureGraph graph, string project, string type)
    {
        var projectNode = graph.AddNode(NodeKind.Project, $"proj:{project}", project);
        var ns = graph.AddNode(NodeKind.Namespace, $"ns:{project}:{project}", project, projectNode.Id);
        return graph.AddNode(NodeKind.Class, $"{project}|T:{type}", type[(type.LastIndexOf('.') + 1)..], ns.Id);
    }
}
