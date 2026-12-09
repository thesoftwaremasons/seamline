using Seamline.Graph.Model;

namespace Seamline.Findings.Rules;

public sealed class CoverageRules(Coverage coverage, double unresolvedThreshold = 0.10) : IRule
{
    public IEnumerable<Finding> Evaluate(ArchitectureGraph graph)
    {
        foreach (var failed in coverage.Projects.Failed)
        {
            var project = graph.GetNode(failed.Project);
            yield return new Finding(
                StableId.ForFinding("SL-COV-001", [project.Id]),
                "SL-COV-001",
                $"Project {project.Name} failed to load",
                "coverage",
                Severity.Major,
                Confidence.Certain,
                new FindingSubjects([project.Id], []),
                [.. project.Evidence],
                EvidenceMode.Disjunctive,
                failed.Reason,
                "Nothing inside this project is in the graph, so dependencies into or out of it are missing from every other result.",
                new SortedDictionary<string, object>(StringComparer.Ordinal) { ["diagnostics"] = failed.Diagnostics },
                []);
        }

        var byProject = graph.Edges
            .Where(e => e.Kind != EdgeKind.DependsOn)
            .GroupBy(e => graph.TryGetNode(e.Source, out var source) ? graph.AncestorOrSelf(source, NodeKind.Project)?.Id : null)
            .Where(g => g.Key is not null)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var group in byProject)
        {
            var total = group.Sum(e => e.Weight);
            var unresolved = group.Where(e => e.Resolution != Resolution.Resolved).ToList();
            var ratio = total == 0 ? 0 : (double)unresolved.Sum(e => e.Weight) / total;
            if (ratio <= unresolvedThreshold)
            {
                continue;
            }

            var project = graph.GetNode(group.Key!);
            if (project.Attributes.GetValueOrDefault("isTest") is true)
            {
                continue;
            }

            yield return new Finding(
                StableId.ForFinding("SL-COV-002", [project.Id]),
                "SL-COV-002",
                $"{Math.Round(ratio * 100)}% of references in {project.Name} are unresolved",
                "coverage",
                Severity.Minor,
                Confidence.Certain,
                new FindingSubjects([project.Id], [.. unresolved.Select(e => e.Id).Order(StringComparer.Ordinal)]),
                [.. unresolved.SelectMany(e => e.Occurrences).Select(o => o.Evidence).Distinct().Order(StringComparer.Ordinal).Take(50)],
                EvidenceMode.Disjunctive,
                $"{unresolved.Sum(e => e.Weight)} of {total} references could not be resolved.",
                "Unresolved references are not proof that a dependency is absent. Results for this project undercount its dependencies.",
                new SortedDictionary<string, object>(StringComparer.Ordinal) { ["unresolvedRatio"] = Math.Round(ratio, 4), ["total"] = total },
                []);
        }
    }
}
