using Seamline.Findings.Rules;
using Seamline.Graph.Model;

namespace Seamline.Findings;

public sealed record FindingsDocument(string Schema, string SchemaVersion, string SnapshotId, IReadOnlyList<Finding> Findings)
{
    public const string Version = "0.1.0";

    public static FindingsDocument Evaluate(ArchitectureGraph graph, Coverage coverage)
    {
        IRule[] rules = [CycleRule.Projects, CycleRule.Namespaces, CycleRule.Types, new CoverageRules(coverage), new DynamicInvocationRule(), new QueryInLoopRule()];
        return new FindingsDocument($"urn:seamline:schema:findings:{Version}", Version, coverage.SnapshotId, Sort(rules.SelectMany(r => r.Evaluate(graph))));
    }

    public FindingsDocument With(IEnumerable<Finding> more) => this with { Findings = Sort(Findings.Concat(more)) };

    private static List<Finding> Sort(IEnumerable<Finding> findings) =>
        [.. findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ThenBy(f => f.Id, StringComparer.Ordinal)];
}
