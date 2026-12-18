using System.Text.Json;
using Seamline.Findings;
using Seamline.Governance;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;
using Seamline.Mcp;
using Spectre.Console;
using Snapshot = Seamline.Mcp.Snapshot;

namespace Seamline.Cli;

internal static class CheckCommand
{
    public static async Task<int> RunAsync(string path, string? snapshotId, string failOn, string? baselinePath, string? policyPath, string? sarifPath, bool json, bool noColor)
    {
        Snapshot snapshot;
        HashSet<string> baseline;
        string sourceRoot;
        (Policy Policy, string Hash)? policy = null;
        try
        {
            var store = new SnapshotStore(SnapshotStore.Locate(path));
            snapshot = store.Load(snapshotId);
            sourceRoot = Path.GetRelativePath(Environment.CurrentDirectory, Path.GetDirectoryName(store.Root)!);
            baseline = baselinePath is null ? [] : LoadBaseline(baselinePath);
            policy = policyPath is null ? null : PolicyLoader.Load(policyPath);
        }
        catch (Exception ex) when (ex is SnapshotNotFoundException or IOException or UnauthorizedAccessException or JsonException or PolicyException)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var evaluated = policy is { } p ? PolicyEvaluator.Evaluate(snapshot.Graph, p.Policy, p.Hash, DateOnly.FromDateTime(DateTime.UtcNow)) : null;
        var findings = snapshot.Findings.Findings.Concat(evaluated?.Findings ?? []).ToList();
        var result = QualityGate.Evaluate(findings, baseline, Enum.Parse<Severity>(failOn, ignoreCase: true));

        if (sarifPath is not null)
        {
            var log = SarifLog.Create(
                findings,
                id => snapshot.Graph.FindEvidence(id)?.Location,
                file => Join(sourceRoot, file),
                Join(sourceRoot, snapshot.Manifest.Input),
                Rules(policy?.Policy),
                baselinePath is null ? null : baseline,
                typeof(CheckCommand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");
            await File.WriteAllTextAsync(sarifPath, log.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n").ConfigureAwait(false);
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                snapshot.Manifest.SnapshotId,
                Policy = evaluated is null ? null : new { Hash = evaluated.PolicyHash, evaluated.Rules, Violations = evaluated.Findings.Count, evaluated.Exempted },
                result.FailOn,
                result.Passed,
                result.Known,
                result.BelowThreshold,
                Blocking = result.Blocking.Select(f => new { f.Id, f.RuleId, f.Severity, f.Message }),
            }, SeamlineJson.Options));
        }
        else
        {
            Report(ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected), snapshot, result, evaluated, policyPath);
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

    private static string Join(string root, string file) =>
        (root is "." or "" ? file : Path.Combine(root, file)).Replace('\\', '/');

    private static Dictionary<string, SarifRule> Rules(Policy? policy)
    {
        var rules = ConsoleReport.RuleNames.ToDictionary(r => r.Key, r => new SarifRule(r.Key, r.Value, r.Value), StringComparer.Ordinal);
        foreach (var rule in policy?.Rules ?? [])
        {
            rules[rule.Id] = new SarifRule(
                rule.Id,
                rule.Title,
                rule.Description ?? (rule.Type == "no_cycles"
                    ? $"No dependency cycles between {rule.Scope}s."
                    : rule.Action == "only"
                        ? $"{rule.Source} may only depend on {rule.Target}."
                        : $"{rule.Source} must not depend on {rule.Target}."));
        }

        return rules;
    }

    private static void Report(IAnsiConsole console, Snapshot snapshot, GateResult result, PolicyResult? policy, string? policyPath)
    {
        if (policy is not null)
        {
            console.MarkupLine($"[grey]Policy[/] {Markup.Escape(Path.GetFileName(policyPath!))} [grey]·[/] {policy.Rules.Count} rules [grey]·[/] {policy.Findings.Count} violations [grey]·[/] {policy.Exempted} exempted");
        }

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
