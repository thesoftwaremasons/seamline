using System.Text.Json;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;
using Seamline.Mcp;
using Spectre.Console;
using Snapshot = Seamline.Mcp.Snapshot;

namespace Seamline.Cli;

internal static class CheckCommand
{
    public static async Task<int> RunAsync(string path, string? snapshotId, string failOn, string? baselinePath, bool json, bool noColor)
    {
        Snapshot snapshot;
        HashSet<string> baseline;
        string sourceRoot;
        try
        {
            var store = new SnapshotStore(SnapshotStore.Locate(path));
            snapshot = store.Load(snapshotId);
            sourceRoot = Path.GetRelativePath(Environment.CurrentDirectory, Path.GetDirectoryName(store.Root)!);
            baseline = baselinePath is null ? [] : LoadBaseline(baselinePath);
        }
        catch (Exception ex) when (ex is SnapshotNotFoundException or IOException or UnauthorizedAccessException or JsonException)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var result = QualityGate.Evaluate(snapshot.Findings.Findings, baseline, Enum.Parse<Severity>(failOn, ignoreCase: true));

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                snapshot.Manifest.SnapshotId,
                result.FailOn,
                result.Passed,
                result.Known,
                result.BelowThreshold,
                Blocking = result.Blocking.Select(f => new { f.Id, f.RuleId, f.Severity, f.Message }),
            }, SeamlineJson.Options));
        }
        else
        {
            Report(ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected), snapshot, result);
        }

        if (!json && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")))
        {
            foreach (var finding in result.Blocking)
            {
                Console.WriteLine(QualityGate.Annotation(finding, id => snapshot.Graph.FindEvidence(id)?.Location, sourceRoot));
            }
        }

        return result.Passed ? ExitCodes.Success : ExitCodes.GateFailed;
    }

    private static HashSet<string> LoadBaseline(string path)
    {
        var file = Directory.Exists(path) ? Path.Combine(path, "findings.json") : path;
        using var stream = File.OpenRead(file);
        var document = JsonSerializer.Deserialize<FindingsDocument>(stream, SeamlineJson.Options)
            ?? throw new InvalidDataException($"{file} is empty.");
        return [.. document.Findings.Select(f => f.Id)];
    }

    private static void Report(IAnsiConsole console, Snapshot snapshot, GateResult result)
    {
        var threshold = WireName.Of(result.FailOn);
        foreach (var finding in result.Blocking)
        {
            var location = finding.Evidence.Select(id => snapshot.Graph.FindEvidence(id)?.Location).FirstOrDefault(l => l is not null);
            console.MarkupLine($"{ConsoleReport.Badge(finding.Severity)} [bold]{Markup.Escape(finding.RuleId)}[/] {Markup.Escape(finding.Message)}");
            if (location is not null && !finding.Message.Contains(location.ToString(), StringComparison.Ordinal))
            {
                console.MarkupLine($"   [grey]{Markup.Escape(location.ToString())}[/]");
            }
        }

        if (result.Blocking.Count > 0)
        {
            console.WriteLine();
        }

        var context = $"[grey]{result.Known} known in the baseline · {result.BelowThreshold} below {threshold}[/]";
        console.MarkupLine(result.Passed
            ? $"[green]✔ Passed[/]: no new findings at {threshold} or above. {context}"
            : $"[red]✖ Failed[/]: {result.Blocking.Count} new finding{(result.Blocking.Count == 1 ? "" : "s")} at {threshold} or above. {context}");
    }
}
