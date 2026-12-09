namespace Seamline.Analysis.DotNet;

public enum AnalysisMode
{
    Safe,
    Trusted,
}

public sealed record LoadFailure(string ProjectPath, string Message);

public sealed record LoadedWorkspace(
    Microsoft.CodeAnalysis.Solution Solution,
    string Root,
    string EntryPath,
    AnalysisMode Mode,
    IReadOnlyList<LoadFailure> Failures,
    IReadOnlyList<string> ProjectFiles)
{
    public IReadOnlyList<string> Notes { get; init; } = [];
}
