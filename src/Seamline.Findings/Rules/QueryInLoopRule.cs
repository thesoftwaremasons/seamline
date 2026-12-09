using Seamline.Graph.Model;

namespace Seamline.Findings.Rules;

public sealed class QueryInLoopRule : IRule
{
    public IEnumerable<Finding> Evaluate(ArchitectureGraph graph)
    {
        foreach (var edge in graph.Edges.Where(e => e.Kind is EdgeKind.Reads or EdgeKind.Writes).OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var looped = edge.Occurrences.Where(o => o.Context?.LoopDepth > 0).ToList();
            if (looped.Count == 0)
            {
                continue;
            }

            var method = graph.GetNode(edge.Source);
            var table = graph.GetNode(edge.Target);
            var kinds = string.Join(", ", looped.SelectMany(o => o.Context!.LoopKinds).Distinct(StringComparer.Ordinal));
            yield return new Finding(
                StableId.ForFinding("SL-DATA-001", [edge.Id]),
                "SL-DATA-001",
                $"Database {(edge.Kind == EdgeKind.Writes ? "write" : "query")} inside a loop",
                "data",
                Severity.Major,
                edge.Confidence,
                new FindingSubjects([method.Id, table.Id], [edge.Id]),
                [.. looped.Select(o => o.Evidence)],
                EvidenceMode.Disjunctive,
                $"{method.Name} {(edge.Kind == EdgeKind.Writes ? "writes" : "reads")} {table.Name} inside a {kinds} loop ({looped[0].Location})",
                "Each iteration issues its own database round trip, so the cost grows with the size of the collection. This is the classic N+1 query.",
                new SortedDictionary<string, object>(StringComparer.Ordinal)
                {
                    ["loopDepth"] = looped.Max(o => o.Context!.LoopDepth),
                    ["sites"] = looped.Count,
                },
                ["Only EF Core DbSet access is detected. A call into a helper that queries is not followed."])
            {
                Assumptions = ["The loop runs more than once in production."],
                Remediation = $"Load the {table.Name} rows for the whole collection in one query before the loop, for example with Where(x => ids.Contains(x.Id)).",
            };
        }
    }
}
