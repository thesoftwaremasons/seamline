using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Seamline.Analysis.DotNet;

internal static class TrustedWorkspaceLoader
{
    public static async Task<LoadedWorkspace> LoadAsync(string entryPath, CancellationToken cancellationToken)
    {
        var workspace = MSBuildWorkspace.Create();
        var failures = new List<LoadFailure>();
        Solution solution;
        if (entryPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            var project = await workspace.OpenProjectAsync(entryPath, cancellationToken: cancellationToken).ConfigureAwait(false);
            solution = project.Solution;
        }
        else
        {
            solution = await workspace.OpenSolutionAsync(entryPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        foreach (var diagnostic in workspace.Diagnostics.Where(d => d.Kind == WorkspaceDiagnosticKind.Failure))
        {
            var path = SafeWorkspaceBuilder.ProjectsOf(entryPath).FirstOrDefault(p => diagnostic.Message.Contains(p, StringComparison.OrdinalIgnoreCase)) ?? entryPath;
            failures.Add(new LoadFailure(path, diagnostic.Message));
        }

        return new LoadedWorkspace(solution, Path.GetDirectoryName(entryPath)!, entryPath, AnalysisMode.Trusted, failures, SafeWorkspaceBuilder.ProjectsOf(entryPath));
    }
}
