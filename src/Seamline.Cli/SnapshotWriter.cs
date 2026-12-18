using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Discovery;
using Seamline.Findings;
using Seamline.Graph.Metrics;
using Seamline.Graph.Serialization;
using Seamline.Migration;
using Seamline.Runtime;

namespace Seamline.Cli;

internal static class SnapshotWriter
{
    public static async Task<string> WriteAsync(string outputRoot, string input, AnalysisResult result, FindingsDocument findings, IReadOnlyList<ExtractionReport> extractions, BoundaryReport boundaries, RuntimeReport? runtime, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(outputRoot, "snapshots", result.Snapshot.Id);
        Directory.CreateDirectory(directory);

        IEnumerable<(string Name, object Content)> extractionFiles = extractions.Select(e => ($"extraction-{FileSafe(e.Module)}.json", (object)e));
        var files = new (string Name, object Content)[]
        {
            ("graph.json", GraphDocument.From(result.Graph, result.Snapshot)),
            ("findings.json", findings),
            ("coverage.json", result.Coverage),
            ("metrics.json", CouplingMetrics.Compute(result.Graph, result.Snapshot.Id)),
            ("boundaries.json", boundaries),
        }.Concat(extractionFiles).Concat(runtime is null ? [] : [("runtime.json", (object)runtime)]).ToArray();

        foreach (var (name, content) in files)
        {
            await WriteJsonAsync(Path.Combine(directory, name), content, cancellationToken).ConfigureAwait(false);
        }

        var manifest = new SnapshotManifest(result.Snapshot.Id, input, result.Coverage.Mode, DateTimeOffset.UtcNow, "complete", [.. files.Select(f => f.Name)]);
        await WriteJsonAsync(Path.Combine(directory, "manifest.json"), manifest, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(outputRoot, "latest.json"), new { result.Snapshot.Id, Path = $"snapshots/{result.Snapshot.Id}" }, cancellationToken).ConfigureAwait(false);
        return directory;
    }

    private static string FileSafe(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? char.ToLowerInvariant(c) : '-'));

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
