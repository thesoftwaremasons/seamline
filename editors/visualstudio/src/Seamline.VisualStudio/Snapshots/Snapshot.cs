namespace Seamline.VisualStudio.Snapshots;

public sealed record Span(string File, int StartLine, int StartColumn, int EndLine, int EndColumn);

public sealed record Problem(
    string FindingId,
    string RuleId,
    string Severity,
    string Title,
    string Message,
    string? Remediation,
    Span Span,
    IReadOnlyList<Span> Related)
{
    public string Describe() => Remediation is null ? $"{Title}: {Message}" : $"{Title}: {Message} Suggested fix: {Remediation}";
}

public sealed record LoadedSnapshot(string Id, string Root, int Findings, IReadOnlyList<Problem> Problems)
{
    public string Summary => $"Seamline: {Findings} finding{(Findings == 1 ? "" : "s")}, {Problems.Count} with a location in code";
}
