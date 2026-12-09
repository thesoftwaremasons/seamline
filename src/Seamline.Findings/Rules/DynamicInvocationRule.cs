using Seamline.Graph.Model;

namespace Seamline.Findings.Rules;

public sealed class DynamicInvocationRule : IRule
{
    public IEnumerable<Finding> Evaluate(ArchitectureGraph graph) =>
        graph.Edges
            .Where(e => e.UnresolvedReason is UnresolvedReason.Reflection or UnresolvedReason.DynamicDispatch)
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .Select(edge =>
            {
                var source = graph.GetNode(edge.Source);
                var target = graph.GetNode(edge.Target);
                var how = edge.UnresolvedReason == UnresolvedReason.Reflection ? "reflection" : "dynamic dispatch";
                return new Finding(
                    StableId.ForFinding("SL-DYN-001", [edge.Id]),
                    "SL-DYN-001",
                    $"{source.Name} calls code through {how}",
                    "structure",
                    Severity.Info,
                    edge.Confidence,
                    new FindingSubjects([source.Id], [edge.Id]),
                    [.. edge.Occurrences.Select(o => o.Evidence)],
                    EvidenceMode.Disjunctive,
                    $"{source.Name} → {target.Name}",
                    "The call target is chosen at runtime, so this dependency is invisible to static analysis and to every metric built on it.",
                    new SortedDictionary<string, object>(StringComparer.Ordinal) { ["sites"] = edge.Weight },
                    []);
            });
}
