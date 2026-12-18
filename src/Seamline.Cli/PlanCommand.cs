using System.Text.Json;
using Seamline.Distributed;
using Seamline.Graph.Serialization;
using Seamline.Mcp;
using Seamline.Migration;

namespace Seamline.Cli;

internal static class PlanCommand
{
    public static async Task<int> RunAsync(string path, string? snapshotId, IReadOnlyList<string> modules, IReadOnlyList<string> assume, IReadOnlyList<string> weights, string format, bool noColor)
    {
        Snapshot snapshot;
        NetworkAssumptions assumptions;
        ReadinessWeights readiness;
        try
        {
            assumptions = NetworkAssumptions.Parse(assume);
            readiness = ReadinessWeights.Parse(weights);
            snapshot = new SnapshotStore(SnapshotStore.Locate(path)).Load(snapshotId);
        }
        catch (Exception ex) when (ex is ArgumentException or SnapshotNotFoundException or IOException or UnauthorizedAccessException or JsonException)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var graph = snapshot.Graph;
        var selectors = modules.Count > 0 ? modules : MigrationCandidates.Projects(graph);
        var boundaries = new List<ModuleBoundary>();
        foreach (var selector in selectors)
        {
            if (ModuleBoundary.Resolve(graph, selector) is not { } module)
            {
                await Console.Error.WriteLineAsync($"No project or namespace named '{selector}' was found.").ConfigureAwait(false);
                return ExitCodes.UsageError;
            }

            boundaries.Add(module);
        }

        var plans = boundaries
            .Select(m => ExtractionImpactAnalyzer.Analyze(graph, m, snapshot.Manifest.SnapshotId, assumptions, readiness).Plan!)
            .ToList();
        var ranking = MigrationPlanner.Rank(plans, boundaries.ToDictionary(b => b.Name, b => b.MatchedBy, StringComparer.Ordinal));
        var ordered = ranking.Select(r => plans.First(p => p.Module == r.Module)).ToList();

        switch (format)
        {
            case "json":
                Console.WriteLine(JsonSerializer.Serialize(new { snapshot.Manifest.SnapshotId, Ranking = ranking, Plans = ordered }, SeamlineJson.Options));
                break;
            case "markdown":
                Console.Write(PlanMarkdown.Render(ranking, ordered));
                break;
            default:
                var console = ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected);
                if (ranking.Count > 1)
                {
                    ConsoleReport.Ranking(console, ranking);
                }

                foreach (var plan in ranking.Count > 1 ? ordered.Take(1) : ordered)
                {
                    ConsoleReport.Plan(console, plan);
                }

                break;
        }

        return ExitCodes.Success;
    }
}
