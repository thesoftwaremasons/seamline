using Seamline.Findings;
using Seamline.Graph.Algorithms;
using Seamline.Graph.Metrics;
using Seamline.Graph.Model;

namespace Seamline.Drift;

public sealed record SnapshotState(string SnapshotId, string? Input, DateTimeOffset? CreatedAt, ArchitectureGraph Graph, IReadOnlyList<Finding> Findings, Coverage Coverage);

public static class DriftAnalyzer
{
    private static readonly HashSet<string> CycleRules = ["SL-CYCLE-001", "SL-CYCLE-002", "SL-CYCLE-003"];
    private static readonly HashSet<EdgeKind> ProjectKinds = [EdgeKind.DependsOn, EdgeKind.References, EdgeKind.Calls, EdgeKind.Inherits, EdgeKind.Implements];

    public static DriftReport Compare(SnapshotState before, SnapshotState after)
    {
        var addedElements = Elements(after.Graph, before.Graph);
        var removedElements = Elements(before.Graph, after.Graph);

        var beforeDependencies = Dependencies(before.Graph);
        var afterDependencies = Dependencies(after.Graph);
        var addedDependencies = Difference(afterDependencies, beforeDependencies);
        var removedDependencies = Difference(beforeDependencies, afterDependencies);

        var beforeTables = TableAccess(before.Graph);
        var afterTables = TableAccess(after.Graph);
        var addedTables = afterTables.Except(beforeTables).Order(Comparer<TableAccessChange>.Create(CompareTable)).ToList();
        var removedTables = beforeTables.Except(afterTables).Order(Comparer<TableAccessChange>.Create(CompareTable)).ToList();

        var beforeIds = before.Findings.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var afterIds = after.Findings.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var newFindings = Changes(after.Findings.Where(f => !beforeIds.Contains(f.Id)));
        var resolvedFindings = Changes(before.Findings.Where(f => !afterIds.Contains(f.Id)));

        var metrics = MetricChanges(before.Graph, after.Graph);
        var notes = new List<string>();
        if (!string.Equals(before.Coverage.Mode, after.Coverage.Mode, StringComparison.Ordinal))
        {
            notes.Add($"The snapshots were analysed in different modes ({before.Coverage.Mode} and {after.Coverage.Mode}), so some differences come from what each mode can resolve.");
        }

        if (Math.Abs(after.Coverage.References.ResolvedRatio - before.Coverage.References.ResolvedRatio) >= 0.05)
        {
            notes.Add("Resolved references changed by 5 points or more, so some dependencies may appear or disappear because the analysis saw more or less, not because the code changed.");
        }

        var summary = new DriftSummary(
            addedElements.Count,
            removedElements.Count,
            addedDependencies.Count(d => d.Level == "project"),
            removedDependencies.Count(d => d.Level == "project"),
            addedDependencies.Count(d => d.Level == "namespace"),
            removedDependencies.Count(d => d.Level == "namespace"),
            newFindings.Count(f => CycleRules.Contains(f.RuleId)),
            resolvedFindings.Count(f => CycleRules.Contains(f.RuleId)),
            newFindings.Count,
            resolvedFindings.Count,
            addedTables.Count,
            Math.Round(after.Coverage.References.ResolvedRatio - before.Coverage.References.ResolvedRatio, 4));

        return new DriftReport(
            $"urn:seamline:schema:drift:{DriftReport.Version}",
            DriftReport.Version,
            Side(before),
            Side(after),
            summary,
            addedElements,
            removedElements,
            addedDependencies,
            removedDependencies,
            addedTables,
            removedTables,
            newFindings,
            resolvedFindings,
            metrics,
            notes);
    }

    private static SnapshotSide Side(SnapshotState state) => new(state.SnapshotId, state.Input, state.CreatedAt, state.Coverage);

    private static List<ElementChange> Elements(ArchitectureGraph graph, ArchitectureGraph other) =>
        [.. graph.Nodes
            .Where(n => n.Kind is NodeKind.Project or NodeKind.Namespace or NodeKind.Table || (Rollup.IsType(n) && IsTopLevel(graph, n)))
            .Where(n => !other.TryGetNode(n.Id, out _))
            .Select(n => new ElementChange(n.Kind, n.Name, n.Kind == NodeKind.Project ? null : graph.AncestorOrSelf(n, NodeKind.Project)?.Name))
            .OrderBy(e => e.Kind)
            .ThenBy(e => e.Project, StringComparer.Ordinal)
            .ThenBy(e => e.Name, StringComparer.Ordinal)];

    private static Dictionary<(string Level, string Source, string Target), DependencyChange> Dependencies(ArchitectureGraph graph)
    {
        var result = new Dictionary<(string, string, string), DependencyChange>();
        void Add(string level, IReadOnlyList<DerivedEdge> derived)
        {
            foreach (var edge in derived)
            {
                var source = graph.GetNode(edge.Source);
                var target = graph.GetNode(edge.Target);
                result[(level, source.Id, target.Id)] = new DependencyChange(level, source.Name, target.Name, edge.Underlying.Sum(e => e.Weight));
            }
        }

        Add("project", Rollup.Derive(graph, Rollup.ToLevel(graph, NodeKind.Project), e => ProjectKinds.Contains(e.Kind)));
        Add("namespace", Rollup.Derive(graph, Rollup.ToLevel(graph, NodeKind.Namespace)));
        return result;
    }

    private static List<DependencyChange> Difference(
        Dictionary<(string Level, string Source, string Target), DependencyChange> left,
        Dictionary<(string Level, string Source, string Target), DependencyChange> right) =>
        [.. left
            .Where(d => !right.ContainsKey(d.Key))
            .Select(d => d.Value)
            .OrderBy(d => d.Level == "project" ? 0 : 1)
            .ThenBy(d => d.Source, StringComparer.Ordinal)
            .ThenBy(d => d.Target, StringComparer.Ordinal)];

    private static HashSet<TableAccessChange> TableAccess(ArchitectureGraph graph) =>
        [.. graph.Edges
            .Where(e => e.Kind is EdgeKind.Reads or EdgeKind.Writes && e.Resolution == Resolution.Resolved)
            .Select(e => (Source: graph.TryGetNode(e.Source, out var s) ? graph.AncestorOrSelf(s, NodeKind.Project) : null, Table: graph.TryGetNode(e.Target, out var t) ? t : null, e.Kind))
            .Where(x => x.Source is not null && x.Table is not null)
            .Select(x => new TableAccessChange(x.Source!.Name, x.Table!.Name, WireName.Of(x.Kind)))];

    private static int CompareTable(TableAccessChange a, TableAccessChange b)
    {
        var table = string.CompareOrdinal(a.Table, b.Table);
        var project = string.CompareOrdinal(a.Project, b.Project);
        return table != 0 ? table : project != 0 ? project : string.CompareOrdinal(a.Access, b.Access);
    }

    private static List<FindingChange> Changes(IEnumerable<Finding> findings) =>
        [.. findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ThenBy(f => f.Id, StringComparer.Ordinal)
            .Select(f => new FindingChange(f.Id, f.RuleId, f.Severity, f.Message))];

    private static List<MetricChange> MetricChanges(ArchitectureGraph before, ArchitectureGraph after)
    {
        var old = CouplingMetrics.Components(before, NodeKind.Project).ToDictionary(m => m.Id, StringComparer.Ordinal);
        return [.. CouplingMetrics.Components(after, NodeKind.Project)
            .Where(m => old.TryGetValue(m.Id, out var o) && (o.AfferentCoupling != m.AfferentCoupling || o.EfferentCoupling != m.EfferentCoupling))
            .Select(m =>
            {
                var o = old[m.Id];
                return new MetricChange(m.Name, o.AfferentCoupling, m.AfferentCoupling, o.EfferentCoupling, m.EfferentCoupling, o.Instability, m.Instability);
            })
            .OrderByDescending(m => Math.Abs(m.EfferentAfter - m.EfferentBefore) + Math.Abs(m.AfferentAfter - m.AfferentBefore))
            .ThenBy(m => m.Project, StringComparer.Ordinal)];
    }

    private static bool IsTopLevel(ArchitectureGraph graph, Node node) =>
        node.ParentId is null || !graph.TryGetNode(node.ParentId, out var parent) || !Rollup.IsType(parent);
}
