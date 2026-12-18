using Seamline.Analysis.DotNet;
using Seamline.Cli;
using Seamline.Migration;

namespace Seamline.IntegrationTests;

public class MigrationPlanTests
{
    [Fact]
    public async Task Inventory_plan_follows_its_findings()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        var report = ExtractionImpactAnalyzer.Analyze(result.Graph, ModuleBoundary.Resolve(result.Graph, "Shop.Inventory")!, result.Snapshot.Id);

        var plan = report.Plan!;

        Assert.Equal("not_ready", plan.Readiness.Band);
        Assert.Equal(
            ["Branch by abstraction", "Batch API", "Expand and contract", "Saga with transactional outbox", "Strangler Fig", "Decommission"],
            plan.Steps.Select(s => s.Pattern));
        Assert.Equal(["prepare", "separate data", "extract", "cut over"], plan.Steps.Select(s => s.Phase).Distinct());
        var findingIds = report.Findings.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(plan.Steps.SelectMany(s => s.Findings), id => Assert.Contains(id, findingIds));
        Assert.Contains(plan.Steps.Single(s => s.Pattern == "Batch API").Tasks, t => t.Contains("OrderService.PlaceAsync", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ranking_puts_projects_without_blockers_first_and_renders_markdown()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        var graph = result.Graph;
        var boundaries = MigrationCandidates.Projects(graph).Select(p => ModuleBoundary.Resolve(graph, p)!).ToList();
        var plans = boundaries.Select(b => ExtractionImpactAnalyzer.Analyze(graph, b, result.Snapshot.Id).Plan!).ToList();

        var ranking = MigrationPlanner.Rank(plans, boundaries.ToDictionary(b => b.Name, b => b.MatchedBy));
        var markdown = PlanMarkdown.Render(ranking, [.. ranking.Select(r => plans.Single(p => p.Module == r.Module))]);

        Assert.DoesNotContain("Shop.Web", ranking.Select(r => r.Module));
        Assert.Equal("Shop.Inventory", ranking[^1].Module);
        Assert.True(ranking.SkipWhile(r => r.Blockers.Count == 0).All(r => r.Blockers.Count > 0));
        Assert.StartsWith("# Proposed extraction order", markdown, StringComparison.Ordinal);
        Assert.Contains("## Migration plan: Shop.Inventory", markdown, StringComparison.Ordinal);
        Assert.Contains("| Data ownership |", markdown, StringComparison.Ordinal);
    }
}
