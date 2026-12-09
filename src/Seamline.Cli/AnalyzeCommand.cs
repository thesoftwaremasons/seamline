using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;
using Spectre.Console;

namespace Seamline.Cli;

internal static class AnalyzeCommand
{
    public static async Task<int> RunAsync(string path, bool trust, string? output, bool json, CancellationToken cancellationToken)
    {
        var input = InputResolver.Resolve(path, out var error);
        if (input is null)
        {
            await Console.Error.WriteLineAsync(error).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var mode = trust ? AnalysisMode.Trusted : AnalysisMode.Safe;
        try
        {
            var result = await DotNetAnalyzer.AnalyzeAsync(input, mode, cancellationToken).ConfigureAwait(false);
            var findings = FindingsDocument.Evaluate(result.Graph, result.Coverage);
            var outputRoot = output ?? Path.Combine(Path.GetDirectoryName(input)!, ".seamline");
            var directory = await SnapshotWriter.WriteAsync(outputRoot, Path.GetFileName(input), result, findings, cancellationToken).ConfigureAwait(false);

            if (json)
            {
                var summary = new
                {
                    result.Snapshot.Id,
                    Directory = directory,
                    result.Coverage,
                    Nodes = result.Graph.Nodes.Count,
                    Edges = result.Graph.Edges.Count,
                    Findings = findings.Findings.GroupBy(f => f.RuleId).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
                };
                Console.WriteLine(JsonSerializer.Serialize(summary, SeamlineJson.Options));
            }
            else
            {
                Render(result, findings, directory);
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
            AnsiConsole.MarkupLine("[yellow]Safe mode:[/] MSBuild was not evaluated and packages were not referenced. Re-run with [bold]--trust[/] for full analysis.");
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
}
