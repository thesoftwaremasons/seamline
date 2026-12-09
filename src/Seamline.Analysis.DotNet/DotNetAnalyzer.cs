using System.Security.Cryptography;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;

namespace Seamline.Analysis.DotNet;

public sealed record AnalysisResult(ArchitectureGraph Graph, Coverage Coverage, SnapshotInfo Snapshot, AnalysisMode Mode);

public static class DotNetAnalyzer
{
    public static readonly AnalyzerInfo Analyzer = new("seamline", "0.1.0");

    public static async Task<AnalysisResult> AnalyzeAsync(string entryPath, AnalysisMode mode, CancellationToken cancellationToken, bool fetchPackages = false)
    {
        var fullPath = Path.GetFullPath(entryPath);
        var workspace = mode == AnalysisMode.Trusted
            ? await LoadTrustedAsync(fullPath, cancellationToken).ConfigureAwait(false)
            : SafeWorkspaceBuilder.Build(fullPath, new SafePackageResolver(fetchPackages));

        var builder = new RoslynGraphBuilder(workspace);
        await builder.BuildAsync(cancellationToken).ConfigureAwait(false);

        var inputHash = await InputHashAsync(workspace.Root, builder.InputFiles, mode, cancellationToken).ConfigureAwait(false);
        var snapshot = new SnapshotInfo(
            StableId.Hash("s_", inputHash),
            inputHash,
            Analyzer,
            [new AnalyzerInfo(RoslynGraphBuilder.AdapterName, RoslynGraphBuilder.AdapterVersion)],
            ".");

        return new AnalysisResult(builder.Graph, builder.Coverage(snapshot.Id), snapshot, mode);
    }

    private static Task<LoadedWorkspace> LoadTrustedAsync(string path, CancellationToken cancellationToken)
    {
        MSBuildBootstrap.EnsureRegistered();
        return TrustedWorkspaceLoader.LoadAsync(path, cancellationToken);
    }

    private static async Task<string> InputHashAsync(string root, IEnumerable<string> files, AnalysisMode mode, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes($"{Analyzer.Version}\n{RoslynGraphBuilder.AdapterVersion}\n{mode}\n"));
        foreach (var file in files.Select(f => (Full: f, Relative: PathUtil.Relative(root, f))).OrderBy(f => f.Relative, StringComparer.Ordinal))
        {
            var content = await File.ReadAllBytesAsync(file.Full, cancellationToken).ConfigureAwait(false);
            var normalized = content.AsSpan().ToArray().Where(b => b != (byte)'\r').ToArray();
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(file.Relative + "\n"));
            hash.AppendData(SHA256.HashData(normalized));
        }

        return "sha256:" + Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
