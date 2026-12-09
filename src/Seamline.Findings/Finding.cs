using Seamline.Graph.Model;

namespace Seamline.Findings;

public enum Severity
{
    Info,
    Minor,
    Major,
    Critical,
}

public enum EvidenceMode
{
    Conjunctive,
    Disjunctive,
}

public sealed record FindingSubjects(IReadOnlyList<string> Nodes, IReadOnlyList<string> Edges);

public sealed record Finding(
    string Id,
    string RuleId,
    string Title,
    string Category,
    Severity Severity,
    Confidence Confidence,
    FindingSubjects Subjects,
    IReadOnlyList<string> Evidence,
    EvidenceMode EvidenceMode,
    string Message,
    string Explanation,
    IReadOnlyDictionary<string, object> Metrics,
    IReadOnlyList<string> Limitations)
{
    public IReadOnlyList<string> Assumptions { get; init; } = [];

    public string? Remediation { get; init; }
}

public interface IRule
{
    IEnumerable<Finding> Evaluate(ArchitectureGraph graph);
}
