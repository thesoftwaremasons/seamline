using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Findings;
using Seamline.Graph.Metrics;
using Seamline.Graph.Serialization;

namespace Seamline.Cli;

internal sealed record Manifest(string SnapshotId, string Input, string Mode, DateTimeOffset CreatedAt, string Status, IReadOnlyList<string> Files);

internal static class SnapshotWriter
{
    public static async Task<string> WriteAsync(string outputRoot, string input, AnalysisResult result, FindingsDocument findings, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(outputRoot, "snapshots", result.Snapshot.Id);
        Directory.CreateDirectory(directory);

        var files = new (string Name, object Content)[]
        {
            ("graph.json", GraphDocument.From(result.Graph, result.Snapshot)),
            ("findings.json", findings),
            ("coverage.json", result.Coverage),
            ("metrics.json", CouplingMetrics.Compute(result.Graph, result.Snapshot.Id)),
        };

        foreach (var (name, content) in files)
        {
            await WriteJsonAsync(Path.Combine(directory, name), content, cancellationToken).ConfigureAwait(false);
        }

        var manifest = new Manifest(result.Snapshot.Id, input, result.Coverage.Mode, DateTimeOffset.UtcNow, "complete", [.. files.Select(f => f.Name)]);
        await WriteJsonAsync(Path.Combine(directory, "manifest.json"), manifest, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(outputRoot, "latest.json"), new { result.Snapshot.Id, Path = $"snapshots/{result.Snapshot.Id}" }, cancellationToken).ConfigureAwait(false);
        return directory;
    }

    private static async Task WriteJsonAsync(string path, object content, CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp";
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, content, content.GetType(), SeamlineJson.Options, cancellationToken).ConfigureAwait(false);
            stream.WriteByte((byte)'\n');
        }

        File.Move(temporary, path, overwrite: true);
    }
}
