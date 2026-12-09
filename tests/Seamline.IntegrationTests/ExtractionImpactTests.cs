using Seamline.Analysis.DotNet;
using Seamline.Distributed;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Migration;

namespace Seamline.IntegrationTests;

public class ExtractionImpactTests
{
    public static TheoryData<AnalysisMode> Modes => [AnalysisMode.Safe, AnalysisMode.Trusted];

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Extracting_inventory_reports_the_planted_distributed_risks(AnalysisMode mode)
    {
        var (result, _) = await Fixture.AnalyzeAsync(mode);

        var report = ExtractionImpactAnalyzer.Analyze(result.Graph, ModuleBoundary.Resolve(result.Graph, "Shop.Inventory")!, result.Snapshot.Id);

        var n1 = Assert.Single(report.Findings, f => f.RuleId == "SL-EXT-001");
        Assert.Contains("OrderService.PlaceAsync calls IInventoryService.Reserve inside a foreach loop", n1.Message, StringComparison.Ordinal);

        var transactions = report.Findings.Where(f => f.RuleId == "SL-EXT-002").ToList();
        Assert.Equal(2, transactions.Count);
        var transaction = Assert.Single(transactions, f => f.Message.StartsWith("OrderService.Checkout opens", StringComparison.Ordinal));
        Assert.DoesNotContain("PaymentLedger.Record", transactions.Single(f => f != transaction).Message, StringComparison.Ordinal);
        Assert.Contains("table Orders", transaction.Message, StringComparison.Ordinal);
        Assert.Contains("PaymentLedger.Record", transaction.Message, StringComparison.Ordinal);

        var shared = Assert.Single(report.Findings, f => f.RuleId == "SL-EXT-003");
        Assert.Equal(Severity.Major, shared.Severity);
        Assert.Contains("Products", shared.Message, StringComparison.Ordinal);

        Assert.Equal("moves_with_module", report.Tables.Single(t => t.Table == "stock_items").Ownership);
        Assert.Equal(["IInventoryService"], report.ContractTypes);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Extracting_inventory_models_latency_availability_and_blast_radius(AnalysisMode mode)
    {
        var (result, _) = await Fixture.AnalyzeAsync(mode);
        var module = ModuleBoundary.Resolve(result.Graph, "Shop.Inventory")!;

        var report = ExtractionImpactAnalyzer.Analyze(result.Graph, module, result.Snapshot.Id, NetworkAssumptions.Default with { LoopIterations = 100 });

        var distributed = report.Distributed;
        Assert.Equal(
            ["OrderService.Checkout", "OrderService.CheckoutAndNotify", "POST /orders/{id:guid}/place", "StockSyncWorker.ExecuteAsync"],
            distributed.BlastRadius.Examples.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(distributed.Entries, e => e.Entry.Contains("<Main>", StringComparison.Ordinal));
        var endpoint = distributed.Entries[0];
        Assert.Equal("POST /orders/{id:guid}/place", endpoint.Entry);
        Assert.Equal(100, endpoint.SequentialRoundTrips);
        Assert.Equal(200, endpoint.AddedLatencyP50Ms);
        Assert.Equal(("OrderService.PlaceAsync", "IInventoryService.Reserve"), (endpoint.TopCalls[0].Caller, endpoint.TopCalls[0].Callee));
        Assert.StartsWith("src/Shop.Orders/Application/OrderService.cs:", endpoint.TopCalls[0].Location, StringComparison.Ordinal);
        Assert.Equal(1, distributed.Entries.Single(e => e.Entry == "StockSyncWorker.ExecuteAsync").RemoteCalls);

        var latency = Assert.Single(report.Findings, f => f.RuleId == "SL-DIST-001");
        Assert.Contains("POST /orders/{id:guid}/place would make 100 sequential network round trips", latency.Message, StringComparison.Ordinal);
        Assert.Contains(report.Findings, f => f.RuleId == "SL-DIST-002");
        Assert.Equal(Severity.Major, Assert.Single(report.Findings, f => f.RuleId == "SL-DIST-003").Severity);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Polling_loops_in_hosted_services_are_not_n_plus_one(AnalysisMode mode)
    {
        var (result, _) = await Fixture.AnalyzeAsync(mode);

        var poll = result.Graph.Edge("StockSyncWorker.ExecuteAsync", EdgeKind.Calls, "IInventoryService.Reserve");
        var report = ExtractionImpactAnalyzer.Analyze(result.Graph, ModuleBoundary.Resolve(result.Graph, "Shop.Inventory")!, result.Snapshot.Id);

        Assert.All(poll.Occurrences, o => Assert.Equal(0, o.Context?.LoopDepth ?? 0));
        Assert.DoesNotContain(report.Findings, f => f.RuleId == "SL-EXT-001" && f.Message.Contains("StockSyncWorker", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Minimal_api_handlers_are_entry_points_and_main_is_not(AnalysisMode mode)
    {
        var (result, _) = await Fixture.AnalyzeAsync(mode);
        var graph = result.Graph;

        var place = graph.Node("POST /orders/{id:guid}/place");
        Assert.Equal(true, place.Attributes["endpoint"]);
        Assert.Equal("/orders/{id:guid}/place", place.Attributes["route"]);
        Assert.Contains(graph.Edges, e => e.Source == place.Id && e.Kind == EdgeKind.Calls && graph.GetNode(e.Target).Name == "OrderService.PlaceAsync");
        Assert.Contains(graph.Edges, e => e.Source == graph.Node("GET /customers").Id && graph.GetNode(e.Target).Name == "Repository.Get");
        Assert.Equal(true, graph.Nodes.Single(n => n.Name == "Program.<Main>$").Attributes["isCompositionRoot"]);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Extracting_the_host_suggests_a_real_module(AnalysisMode mode)
    {
        var (result, _) = await Fixture.AnalyzeAsync(mode);

        var report = ExtractionImpactAnalyzer.Analyze(result.Graph, ModuleBoundary.Resolve(result.Graph, "Shop.Web")!, result.Snapshot.Id);

        var host = Assert.Single(report.Findings, f => f.RuleId == "SL-EXT-005");
        Assert.Contains("Shop.Web contains the application's entry point (its top-level statements)", host.Message, StringComparison.Ordinal);
        Assert.Contains("Shop.Inventory", host.Message, StringComparison.Ordinal);

        var orders = ExtractionImpactAnalyzer.Analyze(result.Graph, ModuleBoundary.Resolve(result.Graph, "Shop.Orders")!, result.Snapshot.Id);
        Assert.DoesNotContain(orders.Findings, f => f.RuleId == "SL-EXT-005");
    }

    [Fact]
    public async Task Detects_dbset_reads_and_writes()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var products = result.Graph.Nodes.Single(n => n.Kind == NodeKind.Table && n.Name == "Products");

        Assert.Contains(result.Graph.Edges, e => e.Kind == EdgeKind.Writes && e.Target == products.Id && result.Graph.GetNode(e.Source).Name == "InventoryService.Discontinue");
        Assert.Contains(result.Graph.Edges, e => e.Kind == EdgeKind.Reads && e.Target == products.Id && result.Graph.GetNode(e.Source).Name == "OrderService.Quote");
    }

    [Fact]
    public async Task Rejects_an_unknown_module()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        Assert.Null(ModuleBoundary.Resolve(result.Graph, "Shop.Nowhere"));
    }
}
