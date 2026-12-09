using System.Collections.Concurrent;
using System.Text.Json;
using Seamline.Findings;
using Seamline.Graph.Metrics;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;

namespace Seamline.Mcp;

public sealed record Snapshot(
    SnapshotManifest Manifest,
    string Directory,
    ArchitectureGraph Graph,
    FindingsDocument Findings,
    Coverage Coverage,
    MetricsDocument Metrics);

public sealed class SnapshotStore
{
    private readonly ConcurrentDictionary<string, Lazy<Snapshot>> _cache = new(StringComparer.Ordinal);

    public SnapshotStore(string root) => Root = Path.GetFullPath(root);

    public string Root { get; }

    public static string Locate(string path)
    {
        var full = Path.GetFullPath(path);
        return File.Exists(Path.Combine(full, "latest.json")) || Directory.Exists(Path.Combine(full, "snapshots"))
            ? full
            : Path.Combine(full, ".seamline");
    }

    public IReadOnlyList<SnapshotManifest> List()
    {
        var snapshots = Path.Combine(Root, "snapshots");
        if (!Directory.Exists(snapshots))
        {
            return [];
        }

        return [.. Directory.EnumerateDirectories(snapshots)
            .Select(d => Path.Combine(d, "manifest.json"))
            .Where(File.Exists)
            .Select(Read<SnapshotManifest>)
            .Where(m => m.Status == "complete")
            .OrderByDescending(m => m.CreatedAt)
            .ThenBy(m => m.SnapshotId, StringComparer.Ordinal)];
    }

    public Snapshot Load(string? snapshotId = null)
    {
        var id = string.IsNullOrWhiteSpace(snapshotId) ? LatestId() : snapshotId.Trim();
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..", StringComparison.Ordinal))
        {
            throw new SnapshotNotFoundException($"'{id}' is not a snapshot id.");
        }

        return _cache.GetOrAdd(id, key => new Lazy<Snapshot>(() => Read(key))).Value;
    }

    private string LatestId()
    {
        var latest = Path.Combine(Root, "latest.json");
        if (File.Exists(latest))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(latest));
            if (document.RootElement.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value)
            {
                return value;
            }
        }

        var snapshots = List();
        return snapshots.Count > 0
            ? snapshots[0].SnapshotId
            : throw new SnapshotNotFoundException($"No snapshot found in {Root}. Run 'seamline analyze' first.");
    }

    private Snapshot Read(string id)
    {
        var directory = Path.Combine(Root, "snapshots", id);
        var manifestPath = Path.Combine(directory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            throw new SnapshotNotFoundException($"Snapshot '{id}' was not found in {Root}.");
        }

        return new Snapshot(
            Read<SnapshotManifest>(manifestPath),
            directory,
            Read<GraphDocument>(Path.Combine(directory, "graph.json")).ToGraph(),
            Read<FindingsDocument>(Path.Combine(directory, "findings.json")),
            Read<Coverage>(Path.Combine(directory, "coverage.json")),
            Read<MetricsDocument>(Path.Combine(directory, "metrics.json")));
    }

    private static T Read<T>(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, SeamlineJson.Options)
            ?? throw new InvalidDataException($"{path} is empty.");
    }
}

public sealed class SnapshotNotFoundException(string message) : Exception(message);
