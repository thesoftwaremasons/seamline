using Seamline.Distributed;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Migration;
using static Seamline.UnitTests.TestGraphs;

namespace Seamline.UnitTests;

public class DistributedImpactTests
{
    private static readonly CallContext InLoop = new(1, ["foreach"], null);

    [Fact]
    public void A_crossing_call_in_a_loop_costs_one_round_trip_per_iteration()
    {
        var graph = new ArchitectureGraph();
        var entry = Operation(graph, "Sales", "Sales.Orders", "Place");
        Calls(graph, entry, Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 10, InLoop);

        var impact = Analyze(graph, "Stock", NetworkAssumptions.Default);

        var place = Assert.Single(impact.Entries);
        Assert.Equal("Sales.Orders.Place", place.Entry);
        Assert.Equal(10, place.RemoteCalls);
        Assert.Equal(10, place.SequentialRoundTrips);
        Assert.Equal(20, place.AddedLatencyP50Ms);
        Assert.Equal(250, place.AddedLatencyP99Ms);
        Assert.Equal(["Stock"], place.DependsOn);
    }

    [Fact]
    public void A_parallel_loop_makes_the_calls_but_not_the_waits()
    {
        var graph = new ArchitectureGraph();
        var entry = Operation(graph, "Sales", "Sales.Orders", "Place");
        Calls(graph, entry, Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 10, new CallContext(1, ["parallel"], null));

        var place = Assert.Single(Analyze(graph, "Stock", NetworkAssumptions.Default).Entries);

        Assert.Equal(10, place.RemoteCalls);
        Assert.Equal(1, place.SequentialRoundTrips);
    }

    [Fact]
    public void Loops_in_callers_multiply_remote_calls_further_down()
    {
        var graph = new ArchitectureGraph();
        var entry = Operation(graph, "Sales", "Sales.Orders", "Import");
        var helper = Operation(graph, "Sales", "Sales.Orders", "PlaceOne");
        Calls(graph, entry, helper, 5, InLoop);
        Calls(graph, helper, Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 20, InLoop);
        Calls(graph, helper, Operation(graph, "Stock", "Stock.Inventory", "Release"), 21);

        var import = Assert.Single(Analyze(graph, "Stock", NetworkAssumptions.Default).Entries);

        Assert.Equal(110, import.RemoteCalls);
        Assert.Equal("Sales.Orders.PlaceOne", import.TopCalls[0].Caller);
        Assert.Equal(100, import.TopCalls[0].CallsPerRequest);
    }

    [Fact]
    public void Raises_latency_finding_with_evidence_when_over_budget()
    {
        var graph = new ArchitectureGraph();
        var entry = Operation(graph, "Sales", "Sales.Orders", "Place");
        Calls(graph, entry, Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 10, InLoop);

        var impact = Analyze(graph, "Stock", NetworkAssumptions.Default with { LoopIterations = 100 });

        var finding = Assert.Single(impact.Findings, f => f.RuleId == "SL-DIST-001");
        Assert.Equal(Severity.Major, finding.Severity);
        Assert.Equal(Confidence.Medium, finding.Confidence);
        Assert.NotEmpty(finding.Evidence);
        Assert.Contains("200 ms", finding.Message, StringComparison.Ordinal);
        Assert.NotEmpty(finding.Assumptions);
    }

    [Fact]
    public void Availability_is_the_product_of_the_service_and_every_call()
    {
        var graph = new ArchitectureGraph();
        var entry = Operation(graph, "Sales", "Sales.Orders", "Place");
        Calls(graph, entry, Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 10, InLoop);

        var impact = Analyze(graph, "Stock", NetworkAssumptions.Default);

        Assert.Equal(Math.Round(0.9995 * Math.Pow(0.9999, 10), 6), impact.Entries[0].Availability);
        Assert.Contains(impact.Findings, f => f.RuleId == "SL-DIST-002");
    }

    [Fact]
    public void Blast_radius_counts_entry_points_outside_the_service_that_wait_on_it()
    {
        var graph = new ArchitectureGraph();
        Calls(graph, Operation(graph, "Sales", "Sales.Orders", "Place"), Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 10);
        Calls(graph, Operation(graph, "Sales", "Sales.Reports", "Daily"), Operation(graph, "Sales", "Sales.Ledger", "Sum"), 11);

        var impact = Analyze(graph, "Stock", NetworkAssumptions.Default);

        Assert.Equal(1, impact.BlastRadius.FailingEntryPoints);
        Assert.Equal(2, impact.BlastRadius.EntryPoints);
        Assert.Equal(0.5, impact.BlastRadius.Share);
        Assert.Equal(Severity.Critical, Assert.Single(impact.Findings, f => f.RuleId == "SL-DIST-003").Severity);
    }

    [Fact]
    public void Recursion_terminates()
    {
        var graph = new ArchitectureGraph();
        var entry = Operation(graph, "Sales", "Sales.Orders", "Place");
        var a = Operation(graph, "Sales", "Sales.Tree", "Walk");
        var b = Operation(graph, "Sales", "Sales.Tree", "Visit");
        Calls(graph, entry, a, 1);
        Calls(graph, a, b, 2, InLoop);
        Calls(graph, b, a, 3);
        Calls(graph, b, Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 4);

        var place = Assert.Single(Analyze(graph, "Stock", NetworkAssumptions.Default).Entries);

        Assert.Equal(10, place.RemoteCalls);
    }

    [Fact]
    public void Extraction_reports_include_the_distributed_model()
    {
        var graph = new ArchitectureGraph();
        Calls(graph, Operation(graph, "Sales", "Sales.Orders", "Place"), Operation(graph, "Stock", "Stock.Inventory", "Reserve"), 10, InLoop);

        var report = ExtractionImpactAnalyzer.Analyze(graph, ModuleBoundary.Resolve(graph, "Stock")!, "s_test");

        Assert.Equal(1, report.Summary.AffectedEntryPoints);
        Assert.Equal(20, report.Summary.WorstAddedLatencyMs);
        Assert.Contains(report.Findings, f => f.RuleId == "SL-DIST-003");
    }

    [Theory]
    [InlineData("rtt=5ms", 5, 0.9995)]
    [InlineData("availability=99.99%", 2, 0.9999)]
    [InlineData("availability=0.99", 2, 0.99)]
    public void Parses_assumption_overrides(string pair, double rtt, double availability)
    {
        var assumptions = NetworkAssumptions.Parse([pair]);

        Assert.Equal(rtt, assumptions.RoundTripMs);
        Assert.Equal(availability, assumptions.ServiceAvailability, 6);
    }

    [Theory]
    [InlineData("latency=5")]
    [InlineData("rtt=fast")]
    [InlineData("availability=150%")]
    [InlineData("rtt")]
    public void Rejects_bad_assumptions(string pair) =>
        Assert.Throws<ArgumentException>(() => NetworkAssumptions.Parse([pair]));

    private static DistributedImpact Analyze(ArchitectureGraph graph, string service, NetworkAssumptions assumptions) =>
        DistributedImpactAnalyzer.Analyze(
            graph,
            id => graph.TryGetNode(id, out var node) && node.Kind == NodeKind.Method ? graph.AncestorOrSelf(node, NodeKind.Project)!.Name : null,
            service,
            service,
            assumptions);
}
