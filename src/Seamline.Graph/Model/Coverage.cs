namespace Seamline.Graph.Model;

public sealed record FailedProject(string Project, string Reason, int Diagnostics);

public sealed record ProjectCoverage(int Total, int Loaded, IReadOnlyList<FailedProject> Failed);

public sealed record DocumentCoverage(int Total, int Analyzed, int Generated);

public sealed record ReferenceCoverage(int Total, int Resolved, int Ambiguous, int Unresolved, IReadOnlyDictionary<string, int> UnresolvedByReason)
{
    public double ResolvedRatio => Total == 0 ? 1 : (double)Resolved / Total;
}

public sealed record Coverage(
    string SnapshotId,
    string Mode,
    ProjectCoverage Projects,
    DocumentCoverage Documents,
    int CompilationErrors,
    ReferenceCoverage References,
    IReadOnlyList<string> Limitations);
