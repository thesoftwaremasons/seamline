using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Distributed;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;
using Seamline.Migration;
using Spectre.Console;
using static System.FormattableString;

namespace Seamline.Cli;

internal static class AnalyzeCommand
{
    public static async Task<int> RunAsync(string path, bool trust, bool fetchPackages, string? output, IReadOnlyList<string> extract, IReadOnlyList<string> assume, bool json, CancellationToken cancellationToken)
    {
        NetworkAssumptions assumptions;
        try
        {
            assumptions = NetworkAssumptions.Parse(assume);
        }
        catch (ArgumentException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var input = InputResolver.Resolve(path, out var error);
        if (input is null)
        {
            await Console.Error.WriteLineAsync(error).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var mode = trust ? AnalysisMode.Trusted : AnalysisMode.Safe;
        try
        {
            var result = await DotNetAnalyzer.AnalyzeAsync(input, mode, cancellationToken, fetchPackages).ConfigureAwait(false);
            var findings = FindingsDocument.Evaluate(result.Graph, result.Coverage);
            var extractions = new List<ExtractionReport>();
            foreach (var selector in extract)
            {
                if (ModuleBoundary.Resolve(result.Graph, selector) is not { } module)
                {
                    await Console.Error.WriteLineAsync($"No project or namespace named '{selector}' was found.").ConfigureAwait(false);
                    return ExitCodes.UsageError;
                }

                extractions.Add(ExtractionImpactAnalyzer.Analyze(result.Graph, module, result.Snapshot.Id, assumptions));
            }

            var outputRoot = output ?? Path.Combine(Path.GetDirectoryName(input)!, ".seamline");
            var directory = await SnapshotWriter.WriteAsync(outputRoot, Path.GetFileName(input), result, findings, extractions, cancellationToken).ConfigureAwait(false);

            if (json)
            {
                var summary = new
                {
                    result.Snapshot.Id,
                    Directory = directory,
                    result.Coverage,
                    Nodes = result.Graph.Nodes.Count,
                    Edges = result.Graph.Edges.Count,
                    Extractions = extractions.Select(e => new { e.Module, e.Summary }),
                    Findings = findings.Findings.GroupBy(f => f.RuleId).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
                };
                Console.WriteLine(JsonSerializer.Serialize(summary, SeamlineJson.Options));
            }
            else
            {
                Render(result, findings, directory);
                extractions.ForEach(RenderExtraction);
            }

            return ExitCodes.Success;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Cancelled. No snapshot was marked complete.").ConfigureAwait(false);
            return ExitCodes.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"Analysis failed: {ex.Message}").ConfigureAwait(false);
            return ExitCodes.AnalysisFailed;
        }
    }

    private static void Render(AnalysisResult result, FindingsDocument findings, string directory)
    {
        if (Console.IsOutputRedirected)
        {
            AnsiConsole.Profile.Width = 160;
        }

        var coverage = result.Coverage;
        if (result.Mode == AnalysisMode.Safe)
        {
            AnsiConsole.MarkupLine("[yellow]Safe mode:[/] MSBuild was not evaluated and no repository code ran. Re-run with [bold]--trust[/] for full analysis.");
        }

        AnsiConsole.MarkupLine($"Projects: [bold]{coverage.Projects.Loaded}[/] loaded, [bold]{coverage.Projects.Failed.Count}[/] failed");
        AnsiConsole.MarkupLine($"References resolved: [bold]{coverage.References.ResolvedRatio * 100:0.0}%[/] ({coverage.References.Resolved} of {coverage.References.Total})");
        AnsiConsole.MarkupLine($"Graph: {result.Graph.Nodes.Count} nodes, {result.Graph.Edges.Count} edges");
        AnsiConsole.WriteLine();

        var table = new Table().AddColumns("Severity", "Rule", "Finding", "Confidence");
        foreach (var finding in findings.Findings.Take(20))
        {
            table.AddRow(
                WireName.Of(finding.Severity),
                finding.RuleId,
                Markup.Escape($"{finding.Title}: {finding.Message}"),
                WireName.Of(finding.Confidence));
        }

        if (findings.Findings.Count > 0)
        {
            AnsiConsole.Write(table);
        }

        AnsiConsole.MarkupLine($"{findings.Findings.Count} findings. Snapshot written to {Markup.Escape(directory)}");
    }

    private static void RenderExtraction(ExtractionReport report)
    {
        var s = report.Summary;
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule($"Extraction impact: {Markup.Escape(report.Module)}").LeftJustified());
        AnsiConsole.MarkupLine($"{s.ModuleTypes} types, {s.ModuleMethods} methods. Calls in: [bold]{s.InboundCallEdges}[/], calls out: [bold]{s.OutboundCallEdges}[/], contract types: [bold]{s.ContractTypes}[/]");
        AnsiConsole.MarkupLine($"Network N+1 risks: [bold]{s.CallsInLoops}[/], split transactions: [bold]{s.SplitTransactions}[/], shared tables: [bold]{s.SharedTables}[/]");
        var d = report.Distributed;
        var a = d.Assumptions;
        AnsiConsole.MarkupLine(Invariant($"If it is down: [bold]{d.BlastRadius.FailingEntryPoints}[/] of {d.BlastRadius.EntryPoints} entry points fail ({d.BlastRadius.Share * 100:0}%). Worst added latency: [bold]{s.WorstAddedLatencyMs:0.#} ms[/]. Worst path availability: [bold]{s.WorstAvailability * 100:0.###}%[/]"));
        AnsiConsole.MarkupLine(Invariant($"[grey]Assuming {a.RoundTripMs:0.##} ms per round trip (p99 {a.RoundTripP99Ms:0.##} ms), {a.LoopIterations} loop iterations, {a.ServiceAvailability * 100:0.###}% service availability, {a.CallFailureRate * 100:0.###}% call failures. Change with --assume.[/]"));

        foreach (var finding in report.Findings)
        {
            AnsiConsole.MarkupLine($"  [bold]{WireName.Of(finding.Severity)}[/] {finding.RuleId} {Markup.Escape(finding.Message)}");
            if (finding.Remediation is not null)
            {
                AnsiConsole.MarkupLine($"    [grey]{Markup.Escape(finding.Remediation)}[/]");
            }
        }
    }
}
