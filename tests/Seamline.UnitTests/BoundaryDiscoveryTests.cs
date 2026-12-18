using Seamline.Discovery;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class BoundaryDiscoveryTests
{
    [Fact]
    public void Groups_tightly_coupled_types_and_names_them_by_namespace()
    {
        var (graph, types) = TwoModules();

        var report = BoundaryDiscovery.Discover(graph, "s_test");

        Assert.Equal(["App.Billing", "App.Catalog"], report.Candidates.Select(c => c.Name).Order(StringComparer.Ordinal));
        var billing = report.Candidates.Single(c => c.Name == "App.Billing");
        Assert.Equal(["Invoice", "InvoiceLine", "Payment"], billing.Members.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal([new CandidateLink("App.Catalog", 1)], billing.DependsOn);
        Assert.True(billing.Cohesion > 0.8);
        Assert.Equal(Confidence.High, billing.Confidence);
        Assert.Contains(types["Price"].Id, report.Candidates.Single(c => c.Name == "App.Catalog").Members.Select(m => m.Id));
    }

    [Fact]
    public void Reports_tables_used_from_more_than_one_candidate()
    {
        var (graph, types) = TwoModules();
        var table = graph.AddNode(NodeKind.Table, "table:products", "products");
        Access(graph, types["Product"], table, EdgeKind.Writes, 3);
        Access(graph, types["Invoice"], table, EdgeKind.Reads, 1);

        var report = BoundaryDiscovery.Discover(graph, "s_test");

        var shared = Assert.Single(report.SharedTables);
        Assert.Equal(("products", "App.Catalog"), (shared.Table, shared.Owner));
        Assert.Equal(["App.Billing", "App.Catalog"], shared.Candidates);
        Assert.Equal(["products"], report.Candidates.Single(c => c.Name == "App.Catalog").Tables);
        Assert.Equal(["products"], report.Candidates.Single(c => c.Name == "App.Billing").SharedTables);
    }

    [Fact]
    public void Change_coupling_pulls_types_together()
    {
        var (graph, types) = TwoModules();
        var commits = Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<string>)["src/Payment.cs", "src/Stock.cs"]).ToList();

        var without = BoundaryDiscovery.Discover(graph, "s_test");
        var with = BoundaryDiscovery.Discover(graph, "s_test", new ChangeHistory(6, commits), new DiscoveryOptions(HistoryWeight: 3));

        Assert.NotEqual(CandidateOf(without, types["Payment"]), CandidateOf(without, types["Stock"]));
        Assert.Equal(CandidateOf(with, types["Payment"]), CandidateOf(with, types["Stock"]));
        Assert.True(with.Inputs.HistoryUsed);
        Assert.Equal(1, with.Inputs.HistoryLinks);
    }

    [Fact]
    public void Co_changes_below_the_minimum_are_ignored()
    {
        var (graph, _) = TwoModules();

        var report = BoundaryDiscovery.Discover(graph, "s_test", new ChangeHistory(1, [["src/Payment.cs", "src/Stock.cs"]]));

        Assert.Equal(0, report.Inputs.HistoryLinks);
    }

    [Fact]
    public void Flags_namespaces_split_across_candidates()
    {
        var (graph, types) = TwoModules();
        var stray = Type(graph, "App.Catalog", "DiscountRule");
        Link(graph, stray, types["Invoice"], 5);
        Link(graph, stray, types["Payment"], 5);

        var report = BoundaryDiscovery.Discover(graph, "s_test");

        var split = Assert.Single(report.NamespaceSplits);
        Assert.Equal("App.Catalog", split.Namespace);
        Assert.Equal(new CandidateShare("App.Billing", 1), split.Candidates[1]);
    }

    [Fact]
    public void Same_input_gives_the_same_report()
    {
        var first = BoundaryDiscovery.Discover(TwoModules().Graph, "s_test");
        var second = BoundaryDiscovery.Discover(TwoModules().Graph, "s_test");

        Assert.Equal(first.Candidates.Select(c => (c.Id, c.Name, c.Cohesion)), second.Candidates.Select(c => (c.Id, c.Name, c.Cohesion)));
    }

    private static string? CandidateOf(BoundaryReport report, Node type) =>
        report.Candidates.FirstOrDefault(c => c.Members.Any(m => m.Id == type.Id))?.Name;

    private static (ArchitectureGraph Graph, Dictionary<string, Node> Types) TwoModules()
    {
        var graph = new ArchitectureGraph();
        var types = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var (ns, name) in new[] { ("App.Billing", "Invoice"), ("App.Billing", "InvoiceLine"), ("App.Billing", "Payment"), ("App.Catalog", "Product"), ("App.Catalog", "Price"), ("App.Catalog", "Stock") })
        {
            types[name] = Type(graph, ns, name);
        }

        Link(graph, types["Invoice"], types["InvoiceLine"], 4);
        Link(graph, types["Invoice"], types["Payment"], 3);
        Link(graph, types["Payment"], types["InvoiceLine"], 2);
        Link(graph, types["Product"], types["Price"], 4);
        Link(graph, types["Product"], types["Stock"], 3);
        Link(graph, types["Stock"], types["Price"], 2);
        Link(graph, types["InvoiceLine"], types["Product"], 1);
        return (graph, types);
    }

    private static Node Type(ArchitectureGraph graph, string ns, string name)
    {
        var type = TestGraphs.Type(graph, ns, name);
        type.Locations.Add(new SourceLocation($"src/{name}.cs", 1, 1, 10, 1));
        return type;
    }

    private static void Link(ArchitectureGraph graph, Node from, Node to, int sites)
    {
        for (var line = 1; line <= sites; line++)
        {
            TestGraphs.Uses(graph, from, to, line);
        }
    }

    private static void Access(ArchitectureGraph graph, Node type, Node table, EdgeKind kind, int sites)
    {
        var method = graph.AddNode(NodeKind.Method, $"{type.Key}.Save", $"{type.Name}.Save", type.Id, "method");
        for (var line = 1; line <= sites; line++)
        {
            graph.AddOccurrence(method.Id, kind, table.Id, TestGraphs.EvidenceAt("a.cs", line, $"{method.Key}->{table.Key}:{line}"));
        }
    }
}
