using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Discovery;
using Seamline.Distributed;
using Seamline.Findings;
using Seamline.Graph.Serialization;
using Seamline.Migration;
using Seamline.Runtime;
using Spectre.Console;

namespace Seamline.Cli;

internal static class AnalyzeCommand
{
    public static async Task<int> RunAsync(string path, bool trust, bool fetchPackages, string? output, IReadOnlyList<string> extract, IReadOnlyList<string> assume, IReadOnlyList<string> weights, bool history, double resolution, IReadOnlyList<string> traces, IReadOnlyList<string> serviceMap, bool json, bool noColor, CancellationToken cancellationToken)
    {
        NetworkAssumptions assumptions;
        ReadinessWeights readiness;
        RuntimeOptions runtimeOptions;
        IReadOnlyList<ObservedSpan> spans;
        try
        {
            assumptions = NetworkAssumptions.Parse(assume);
            readiness = ReadinessWeights.Parse(weights);
            runtimeOptions = RuntimeCommand.Options(serviceMap);
            spans = traces.Count > 0 ? TraceReader.Read(traces) : [];
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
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
        var console = ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected);
        try
        {
            AnalysisResult result = null!;
            FindingsDocument findings = null!;
            var extractions = new List<ExtractionReport>();
            BoundaryReport boundaries = null!;
            RuntimeReport? runtime = null;
            string? missing = null;
            string directory = string.Empty;

            async Task Run(Action<string> report)
            {
                report($"Loading {Path.GetFileName(input)} in {(trust ? "trusted" : "safe")} mode");
                result = await DotNetAnalyzer.AnalyzeAsync(input, mode, cancellationToken, fetchPackages).ConfigureAwait(false);
                report("Evaluating rules");
                findings = FindingsDocument.Evaluate(result.Graph, result.Coverage);
                if (traces.Count > 0)
                {
                    report($"Comparing {spans.Count} spans with the graph");
                    runtime = RuntimeAnalyzer.Analyze(result.Graph, result.Snapshot.Id, spans, runtimeOptions);
                    findings = findings.With(runtime.Findings);
                }

                foreach (var selector in extract)
                {
                    if (ModuleBoundary.Resolve(result.Graph, selector) is not { } module)
                    {
                        missing = selector;
                        return;
                    }

                    report($"Assessing extraction of {selector}");
                    extractions.Add(ExtractionImpactAnalyzer.Analyze(result.Graph, module, result.Snapshot.Id, assumptions, readiness));
                }

                var changes = default(ChangeHistory);
                if (history)
                {
                    report("Reading git history");
                    changes = await ChangeHistory.ReadAsync(Path.GetDirectoryName(input)!, cancellationToken).ConfigureAwait(false);
                }

                report("Discovering candidate boundaries");
                boundaries = BoundaryDiscovery.Discover(result.Graph, result.Snapshot.Id, changes, new DiscoveryOptions(resolution));

                report("Writing snapshot");
                var outputRoot = output ?? Path.Combine(Path.GetDirectoryName(input)!, ".seamline");
                directory = await SnapshotWriter.WriteAsync(outputRoot, Path.GetFileName(input), result, findings, extractions, boundaries, runtime, cancellationToken).ConfigureAwait(false);
            }

            if (json || !console.Profile.Capabilities.Interactive)
            {
                await Run(_ => { }).ConfigureAwait(false);
            }
            else
            {
                await console.Status().Spinner(Spinner.Known.Dots).SpinnerStyle(Style.Parse("grey")).StartAsync("Starting", context => Run(step => context.Status(Markup.Escape(step)))).ConfigureAwait(false);
            }

            if (missing is not null)
            {
                await Console.Error.WriteLineAsync($"No project or namespace named '{missing}' was found.").ConfigureAwait(false);
                return ExitCodes.UsageError;
            }

            if (json)
            {
                var summary = new
                {
                    result.Snapshot.Id,
                    Directory = directory,
                    result.Coverage,
                    Nodes = result.Graph.Nodes.Count,
                    Edges = result.Graph.Edges.Count,
                    Extractions = extractions.Select(e => new { e.Module, e.Summary, Readiness = e.Plan?.Readiness.Score }),
                    Boundaries = new { boundaries.Modularity, Candidates = boundaries.Candidates.Select(c => new { c.Name, c.Types, c.Cohesion }) },
                    Runtime = runtime is null ? null : new { runtime.Inputs, runtime.Calibration },
                    Findings = findings.Findings.GroupBy(f => f.RuleId).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
                };
                Console.WriteLine(JsonSerializer.Serialize(summary, SeamlineJson.Options));
            }
            else
            {
                ConsoleReport.Summary(console, Path.GetFileName(input), result, findings);
                ConsoleReport.Findings(console, findings, directory);
                ConsoleReport.Boundaries(console, boundaries);
                extractions.ForEach(e => ConsoleReport.Extraction(console, e));
                if (runtime is not null)
                {
                    ConsoleReport.Runtime(console, runtime);
                }

                console.MarkupLine(Markup.Escape($"Open it in the dashboard: seamline dashboard \"{Path.GetDirectoryName(Path.GetDirectoryName(directory))}\""));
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
}
