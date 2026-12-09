using Seamline.Analysis.DotNet;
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
