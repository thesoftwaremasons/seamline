using Seamline.Analysis.DotNet;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Runtime;

namespace Seamline.IntegrationTests;

public class RuntimeEvidenceTests
{
    [Fact]
    public async Task Traces_are_checked_against_the_static_graph()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var report = RuntimeAnalyzer.Analyze(result.Graph, result.Snapshot.Id, TraceReader.Read([Fixture.Traces]));

        Assert.Equal(5, report.Inputs.Traces);
        Assert.Equal("Shop.Web", report.Services.Single(s => s.Name == "shop-web").Project);

        var missing = Assert.Single(report.Findings, f => f.RuleId == "SL-RUN-001");
        Assert.StartsWith("OrderService.PlaceAsync called InventoryService.Reserve 10 times", missing.Message, StringComparison.Ordinal);

        Assert.Equal(
            ["pricing-api → tax-api", "shop-web → pricing-api", "tax-api → rates-api"],
            report.ServiceCalls.Where(c => !c.StaticDependency).Select(c => $"{c.From} → {c.To}"));
        Assert.Equal(3, report.Findings.Count(f => f.RuleId == "SL-RUN-002"));
        Assert.Equal(1, report.ServiceCalls.Single(c => c.From == "shop-web").Errors);

        var audit = Assert.Single(report.Tables, t => t.Table == "audit_log");
        Assert.False(audit.Static);
        Assert.Equal("Shop.Orders", audit.Project);
        Assert.Equal(Severity.Major, Assert.Single(report.Findings, f => f.RuleId == "SL-RUN-003").Severity);

        var chain = Assert.Single(report.Chains);
        Assert.Equal(["shop-web", "pricing-api", "tax-api", "rates-api"], chain.Services);
        Assert.Contains(report.Findings, f => f.RuleId == "SL-RUN-004");

        Assert.NotNull(report.Calibration);
        Assert.Equal(15, report.Calibration.Samples);
        Assert.Contains(result.Graph.Evidence, e => e.Category == EvidenceCategory.RuntimeObserved);
    }

    [Fact]
    public async Task Services_can_be_mapped_to_projects_by_name()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var report = RuntimeAnalyzer.Analyze(
            result.Graph,
            result.Snapshot.Id,
            TraceReader.Read([Fixture.Traces]),
            new RuntimeOptions(new Dictionary<string, string> { ["pricing-api"] = "Shop.Payments" }));

        Assert.Equal("Shop.Payments", report.Services.Single(s => s.Name == "pricing-api").Project);
    }
}
