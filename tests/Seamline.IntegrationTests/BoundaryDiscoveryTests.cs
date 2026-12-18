using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Discovery;
using Seamline.Graph.Serialization;

namespace Seamline.IntegrationTests;

public class BoundaryDiscoveryTests
{
    [Fact]
    public async Task Finds_payments_as_a_candidate_and_products_as_a_shared_table()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var report = BoundaryDiscovery.Discover(result.Graph, result.Snapshot.Id);

        var payments = Assert.Single(report.Candidates, c => c.Name == "Shop.Payments");
        Assert.Contains("IPaymentGateway", payments.Core);
        Assert.All(payments.Members, m => Assert.Equal("Shop.Payments", m.Project));
        Assert.Contains(report.SharedTables, t => t.Table == "Products" && t.Candidates.Count >= 2);
        Assert.DoesNotContain(report.Candidates.SelectMany(c => c.Members), m => m.Name == "Program" && m.Project != "Shop.Web");
        Assert.True(report.Modularity > 0.2);
    }

    [Fact]
    public async Task Same_snapshot_gives_byte_identical_boundaries()
    {
        var (first, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        var (second, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        Assert.Equal(
            JsonSerializer.Serialize(BoundaryDiscovery.Discover(first.Graph, first.Snapshot.Id), SeamlineJson.Options),
            JsonSerializer.Serialize(BoundaryDiscovery.Discover(second.Graph, second.Snapshot.Id), SeamlineJson.Options));
    }
}
