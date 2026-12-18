using System.Text.Json;
using System.Text.RegularExpressions;

namespace Seamline.VisualStudio.Snapshots;

public static partial class SnapshotReader
{
    private const int MaxLocationsPerFinding = 20;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj" };

    public static IReadOnlyList<string> FindSnapshotFolders(string root, int depth = 3)
    {
        var found = new List<string>();
        Visit(root, 0);
        found.Sort(StringComparer.Ordinal);
        return found;

        void Visit(string directory, int level)
        {
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(directory).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (name == ".seamline")
                {
                    if (File.Exists(Path.Combine(child, "latest.json")))
                    {
                        found.Add(child);
                    }
                }
                else if (level < depth && !name.StartsWith('.') && !SkippedFolders.Contains(name))
                {
                    Visit(child, level + 1);
                }
            }
        }
    }

    public static LoadedSnapshot Load(string seamlineFolder)
    {
        var latest = Read<Latest>(Path.Combine(seamlineFolder, "latest.json"));
        var directory = Path.Combine(seamlineFolder, latest.Path ?? Path.Combine("snapshots", latest.Id));
        var findings = Read<FindingsFile>(Path.Combine(directory, "findings.json")).Findings ?? [];
        var extractions = Directory.EnumerateFiles(directory, "extraction-*.json")
            .Order(StringComparer.Ordinal)
            .SelectMany(file => Read<FindingsFile>(file).Findings ?? []);
        var graph = Read<GraphFile>(Path.Combine(directory, "graph.json"));
        var locations = (graph.Evidence ?? [])
            .Where(evidence => evidence.Location is not null)
            .GroupBy(evidence => evidence.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Location!, StringComparer.Ordinal);
        var root = Path.GetDirectoryName(Path.GetFullPath(seamlineFolder))!;

        var problems = new List<Problem>();
        foreach (var finding in findings.Concat(extractions))
        {
            var spans = finding.Evidence
                .Select(id => locations.GetValueOrDefault(id))
                .OfType<Span>()
                .DistinctBy(span => (span.File, span.StartLine, span.StartColumn))
                .Take(MaxLocationsPerFinding)
                .Select(span => span with { File = Path.GetFullPath(Path.Combine(root, span.File)) })
                .ToList();
            if (spans.Count == 0)
            {
                continue;
            }

            problems.Add(new Problem(finding.Id, finding.RuleId, finding.Severity, finding.Title, finding.Message, finding.Remediation, spans[0], spans[1..]));
        }

        return new LoadedSnapshot(latest.Id, root, findings.Count, problems);
    }

    public static string? ParseDashboardAddress(string output)
    {
        var match = DashboardAddress().Match(output);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"Dashboard: (http://\S+)")]
    private static partial Regex DashboardAddress();

    private static T Read<T>(string file)
    {
        using var stream = File.OpenRead(file);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException($"{file} is empty.");
    }

    private sealed record Latest(string Id, string? Path);

    private sealed record FindingsFile(List<Finding>? Findings);

    private sealed record Finding(string Id, string RuleId, string Title, string Severity, string Message, List<string> Evidence, string? Remediation);

    private sealed record GraphFile(List<Evidence>? Evidence);

    private sealed record Evidence(string Id, Span? Location);
}
