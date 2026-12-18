using System.Text.Json;
using Seamline.Graph.Serialization;
using Seamline.Mcp;
using Seamline.Runtime;

namespace Seamline.Cli;

internal static class RuntimeCommand
{
    public static async Task<int> RunAsync(string path, string? snapshotId, IReadOnlyList<string> traces, IReadOnlyList<string> serviceMap, bool json, bool noColor)
    {
        RuntimeReport report;
        try
        {
            var options = Options(serviceMap);
            var snapshot = new SnapshotStore(SnapshotStore.Locate(path)).Load(snapshotId);
            var spans = TraceReader.Read(traces);
            report = RuntimeAnalyzer.Analyze(snapshot.Graph, snapshot.Manifest.SnapshotId, spans, options);
        }
        catch (Exception ex) when (ex is SnapshotNotFoundException or ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, SeamlineJson.Options));
        }
        else
        {
            ConsoleReport.Runtime(ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected), report);
        }

        return ExitCodes.Success;
    }

    public static RuntimeOptions Options(IReadOnlyList<string> serviceMap)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in serviceMap)
        {
            var separator = entry.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0 || separator == entry.Length - 1)
            {
                throw new ArgumentException($"--service-map expects service=Project, got '{entry}'.");
            }

            map[entry[..separator].Trim()] = entry[(separator + 1)..].Trim();
        }

        return new RuntimeOptions(map);
    }
}
