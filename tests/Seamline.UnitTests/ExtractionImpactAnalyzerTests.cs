using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Migration;

namespace Seamline.UnitTests;

public class ExtractionImpactAnalyzerTests
{
    private static readonly EvidenceProducer Producer = new("test", "0.0.0");

    [Fact]
    public void Flags_a_crossing_call_inside_a_loop()
    {
        var (graph, caller, callee) = TwoModules();
        Call(graph, caller, callee, 10, new CallContext(1, ["foreach"], null));

        var report = Analyze(graph, "Stock");

        var finding = Assert.Single(Extraction(report));
        Assert.Equal("SL-EXT-001", finding.RuleId);
        Assert.Equal(Severity.Major, finding.Severity);
        Assert.NotNull(finding.Remediation);
    }

    [Fact]
    public void Ignores_loops_that_stay_inside_one_side()
    {
        var (graph, caller, _) = TwoModules();
        var sibling = Method(graph, "Sales", "Sales.Helper", "Run");
        Call(graph, caller, sibling, 10, new CallContext(2, ["for", "foreach"], null));

        Assert.Empty(Analyze(graph, "Stock").Findings);
    }

    [Fact]
    public void Flags_a_transaction_whose_participants_end_up_on_both_sides()
    {
        var (graph, caller, callee) = TwoModules();
        var local = Method(graph, "Sales", "Sales.Ledger", "Record");
        var scope = new CallContext(0, [], "t_1");
        Call(graph, caller, callee, 10, scope);
        Call(graph, caller, local, 11, scope);

        var finding = Assert.Single(Extraction(Analyze(graph, "Stock")));

        Assert.Equal("SL-EXT-002", finding.RuleId);
        Assert.Equal(Severity.Critical, finding.Severity);
    }

    [Fact]
    public void Separates_owned_tables_from_shared_ones()
    {
        var (graph, caller, callee) = TwoModules();
        var owned = graph.AddNode(NodeKind.Table, "table:stock", "stock");
        var shared = graph.AddNode(NodeKind.Table, "table:products", "products");
        Access(graph, callee, EdgeKind.Writes, owned, 1);
        Access(graph, callee, EdgeKind.Writes, shared, 2);
        Access(graph, caller, EdgeKind.Writes, shared, 3);

        var report = Analyze(graph, "Stock");

        Assert.Equal("moves_with_module", report.Tables.Single(t => t.Table == "stock").Ownership);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("SL-EXT-003", finding.RuleId);
        Assert.Equal(Severity.Critical, finding.Severity);
    }

    [Fact]
    public void Ignores_callers_in_test_projects()
    {
        var (graph, _, callee) = TwoModules();
        var test = Method(graph, "Stock.Tests", "Stock.Tests.InventoryTests", "Reserves");
        graph.FindByKey(NodeKind.Project, "proj:Stock.Tests")!.Attributes["isTest"] = true;
        Call(graph, test, callee, 10, new CallContext(1, ["foreach"], null));

        var report = Analyze(graph, "Stock");

        Assert.Empty(report.Findings);
        Assert.Empty(report.Inbound);
    }

    private static IEnumerable<Finding> Extraction(ExtractionReport report) =>
        report.Findings.Where(f => f.RuleId.StartsWith("SL-EXT-", StringComparison.Ordinal));

    private static ExtractionReport Analyze(ArchitectureGraph graph, string module) =>
        ExtractionImpactAnalyzer.Analyze(graph, ModuleBoundary.Resolve(graph, module)!, "s_test");

    private static (ArchitectureGraph Graph, Node Caller, Node Callee) TwoModules()
    {
        var graph = new ArchitectureGraph();
        return (graph, Method(graph, "Sales", "Sales.Orders", "Place"), Method(graph, "Stock", "Stock.Inventory", "Reserve"));
    }

    private static Node Method(ArchitectureGraph graph, string project, string type, string name)
    {
        var projectNode = graph.AddNode(NodeKind.Project, $"proj:{project}", project);
        var ns = graph.AddNode(NodeKind.Namespace, $"ns:{project}:{project}", project, projectNode.Id);
        var typeNode = graph.AddNode(NodeKind.Class, $"{project}|T:{type}", type, ns.Id);
        return graph.AddNode(NodeKind.Method, $"{project}|M:{type}.{name}", $"{type}.{name}", typeNode.Id, "method");
    }

    private static void Call(ArchitectureGraph graph, Node from, Node to, int line, CallContext context) =>
        graph.AddOccurrence(from.Id, EdgeKind.Calls, to.Id, Evidence(line, from, to), context);

    private static void Access(ArchitectureGraph graph, Node from, EdgeKind kind, Node table, int line) =>
        graph.AddOccurrence(from.Id, kind, table.Id, Evidence(line, from, table));

    private static Evidence Evidence(int line, Node from, Node to)
    {
        var location = new SourceLocation("a.cs", line, 1, line, 5);
        return new Evidence(StableId.ForEvidence("test", location, from.Id + to.Id), EvidenceCategory.CompilerResolved, "test", Producer, location, from.Id + to.Id);
    }
}
