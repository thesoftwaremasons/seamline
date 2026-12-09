using Seamline.Graph.Algorithms;
using Seamline.Graph.Model;

namespace Seamline.Findings.Rules;

public sealed class CycleRule : IRule
{
    private readonly string _ruleId;
    private readonly string _level;
    private readonly Severity _severity;
    private readonly Func<ArchitectureGraph, IReadOnlyList<DerivedEdge>> _derive;

    private CycleRule(string ruleId, string level, Severity severity, Func<ArchitectureGraph, IReadOnlyList<DerivedEdge>> derive)
    {
        _ruleId = ruleId;
        _level = level;
        _severity = severity;
        _derive = derive;
    }

    public static CycleRule Namespaces { get; } = new(
        "SL-CYCLE-001", "Namespace", Severity.Major, g => Rollup.Derive(g, Rollup.ToLevel(g, NodeKind.Namespace)));

    public static CycleRule Types { get; } = new(
        "SL-CYCLE-002", "Type", Severity.Minor, g => Rollup.Derive(g, Rollup.ToTopLevelType(g)));

    public static CycleRule Projects { get; } = new(
        "SL-CYCLE-003", "Project", Severity.Critical, g => Rollup.Derive(g, Rollup.ToLevel(g, NodeKind.Project), e => e.Kind == EdgeKind.DependsOn));

    public IEnumerable<Finding> Evaluate(ArchitectureGraph graph)
    {
        var derived = _derive(graph);
        var compact = Rollup.ToCompact(derived);
        var byPair = derived.ToDictionary(d => (d.Source, d.Target));

        foreach (var component in StronglyConnectedComponents.Cycles(compact))
        {
            var members = component.Select(compact.IdOf).ToArray();
            var memberSet = component.ToHashSet();
            var internalEdges = derived
                .Where(d => memberSet.Contains(compact.IndexOf(d.Source)) && memberSet.Contains(compact.IndexOf(d.Target)))
                .ToList();
            var underlying = internalEdges.SelectMany(d => d.Underlying).DistinctBy(e => e.Id).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();

            var walk = StronglyConnectedComponents.ShortestCycleThrough(compact, component[0], memberSet).Select(compact.IdOf).ToList();
            var names = walk.Append(walk[0]).Select(id => graph.GetNode(id).Name);
            var witness = walk.Select((id, i) => byPair[(id, walk[(i + 1) % walk.Count])]).ToList();

            yield return new Finding(
                StableId.ForFinding(_ruleId, members),
                _ruleId,
                $"{_level} dependency cycle ({members.Length} members)",
                "structure",
                _severity,
                internalEdges.Min(d => d.Confidence),
                new FindingSubjects(members, [.. underlying.Select(e => e.Id)]),
                [.. witness.SelectMany(d => d.Underlying).SelectMany(e => e.Occurrences).Select(o => o.Evidence).Distinct().Order(StringComparer.Ordinal).Take(50)],
                EvidenceMode.Conjunctive,
                string.Join(" → ", names),
                $"Each {_level.ToLowerInvariant()} in this cycle depends, directly or transitively, on every other one, so none of them can be changed, tested or extracted independently.",
                new SortedDictionary<string, object>(StringComparer.Ordinal)
                {
                    ["cycleSize"] = members.Length,
                    ["edgeCount"] = internalEdges.Count,
                    ["underlyingEdges"] = underlying.Count,
                },
                ["Interface and virtual calls are linked to the declared member only."]);
        }
    }
}
