using Seamline.Distributed;
using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.Migration;

public static class ExtractionImpactAnalyzer
{
    private static readonly HashSet<EdgeKind> StructuralKinds = [EdgeKind.Calls, EdgeKind.References, EdgeKind.Inherits, EdgeKind.Implements];

    public const string Remainder = "the rest of the system";

    public static ExtractionReport Analyze(ArchitectureGraph graph, ModuleBoundary module, string snapshotId, NetworkAssumptions? assumptions = null, ReadinessWeights? weights = null)
    {
        var codeEdges = graph.Edges
            .Where(e => e.Resolution == Resolution.Resolved && StructuralKinds.Contains(e.Kind) && module.IsCode(e.Source) && module.IsCode(e.Target))
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .ToList();
        var calls = codeEdges.Where(e => e.Kind == EdgeKind.Calls && IsOperation(graph.GetNode(e.Target))).ToList();
        var inbound = calls.Where(e => !module.Contains(e.Source) && module.Contains(e.Target)).ToList();
        var outbound = calls.Where(e => module.Contains(e.Source) && !module.Contains(e.Target)).ToList();
        var tables = TableUsages(graph, module);
        var contracts = ContractTypes(graph, module, codeEdges);

        var findings = new List<Finding>();
        findings.AddRange(CallsInLoops(graph, module, inbound.Concat(outbound)));
        findings.AddRange(SplitTransactions(graph, module, tables));
        findings.AddRange(SharedTables(graph, module, tables));
        if (CircularDependency(graph, module, codeEdges) is { } circular)
        {
            findings.Add(circular);
        }

        if (inbound.Count == 0 && HostOf(graph, module) is { } host)
        {
            findings.Add(HostTarget(graph, module, host));
        }

        var distributed = DistributedImpactAnalyzer.Analyze(
            graph,
            id => module.IsCode(id) ? (module.Contains(id) ? module.Name : Remainder) : null,
            module.Name,
            module.Name,
            assumptions ?? NetworkAssumptions.Default);
        findings.AddRange(distributed.Findings);

        findings = [.. findings.OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal)];

        var moduleNodes = graph.Nodes.Where(n => module.Contains(n.Id)).ToList();
        var summary = new ExtractionSummary(
            moduleNodes.Count(n => n.Kind is NodeKind.Class or NodeKind.Interface),
            moduleNodes.Count(n => n.Kind == NodeKind.Method),
            inbound.Count,
            outbound.Count,
            findings.Count(f => f.RuleId == "SL-EXT-001"),
            findings.Count(f => f.RuleId == "SL-EXT-002"),
            tables.Count(t => t.Usage.Ownership == "shared"),
            contracts.Count,
            distributed.AffectedEntryPoints,
            distributed.BlastRadius.Share,
            distributed.Entries.Select(e => e.AddedLatencyP50Ms).DefaultIfEmpty(0).Max(),
            distributed.Entries.Select(e => e.Availability).DefaultIfEmpty(1).Min());

        var report = new ExtractionReport(
            $"urn:seamline:schema:extraction:{ExtractionReport.Version}",
            ExtractionReport.Version,
            snapshotId,
            module.Name,
            module.MatchedBy,
            summary,
            [.. inbound.Select(e => ToBoundaryCall(graph, e))],
            [.. outbound.Select(e => ToBoundaryCall(graph, e))],
            [.. tables.Select(t => t.Usage)],
            contracts,
            findings,
            distributed);
        return report with { Plan = MigrationPlanner.Plan(graph, module, report, weights) };
    }

    private static bool IsOperation(Node node) => node.Kind == NodeKind.Method && node.Subkind == "method";

    private static BoundaryCall ToBoundaryCall(ArchitectureGraph graph, Edge edge) => new(
        graph.GetNode(edge.Source).Name,
        graph.GetNode(edge.Target).Name,
        edge.Weight,
        edge.Occurrences.Exists(o => o.Context?.LoopDepth > 0),
        edge.Occurrences.Exists(o => o.Context?.TransactionScope is not null));

    private static IEnumerable<Finding> CallsInLoops(ArchitectureGraph graph, ModuleBoundary module, IEnumerable<Edge> crossing)
    {
        foreach (var edge in crossing.OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var looped = edge.Occurrences.Where(o => o.Context?.LoopDepth > 0).ToList();
            if (looped.Count == 0)
            {
                continue;
            }

            var caller = graph.GetNode(edge.Source);
            var callee = graph.GetNode(edge.Target);
            var first = looped[0];
            var kinds = string.Join(", ", looped.SelectMany(o => o.Context!.LoopKinds).Distinct(StringComparer.Ordinal));
            yield return new Finding(
                StableId.ForFinding("SL-EXT-001", [module.Name, edge.Id]),
                "SL-EXT-001",
                $"Call inside a loop would become a network N+1",
                "distributed",
                Severity.Major,
                edge.Confidence,
                new FindingSubjects([caller.Id, callee.Id], [edge.Id]),
                [.. looped.Select(o => o.Evidence)],
                EvidenceMode.Disjunctive,
                $"{caller.Name} calls {callee.Name} inside a {kinds} loop ({first.Location})",
                $"{callee.Name} is on the other side of the {module.Name} boundary. Today the call is in-process. After extraction every iteration is a network round trip, so latency and failure probability grow with the size of the collection.",
                new SortedDictionary<string, object>(StringComparer.Ordinal)
                {
                    ["loopDepth"] = looped.Max(o => o.Context!.LoopDepth),
                    ["sites"] = looped.Count,
                },
                ["Interface calls are attributed to the declared member; the implementation may differ."])
            {
                Assumptions = ["The loop runs more than once in production.", $"{module.Name} is deployed as a separate service."],
                Remediation = $"Add a batch operation to {module.Name} that takes the whole collection, or move the loop behind the boundary.",
            };
        }
    }

    private static IEnumerable<Finding> SplitTransactions(ArchitectureGraph graph, ModuleBoundary module, IReadOnlyList<(TableUsage Usage, Node Table)> tables)
    {
        var tableSide = tables.ToDictionary(t => t.Table.Id, t => t.Usage.Ownership == "moves_with_module", StringComparer.Ordinal);
        var scopes = graph.Edges
            .Where(e => e.Resolution == Resolution.Resolved && !module.IsTest(e.Source))
            .SelectMany(e => e.Occurrences.Where(o => o.Context?.TransactionScope is not null).Select(o => (Edge: e, Occurrence: o)))
            .GroupBy(x => x.Occurrence.Context!.TransactionScope!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var scope in scopes)
        {
            var participants = scope
                .Select(x => (x.Edge, Node: graph.GetNode(x.Edge.Target)))
                .Where(x => IsOperation(x.Node) || x.Node.Kind == NodeKind.Table)
                .Select(x => (x.Edge, x.Node, Inside: x.Node.Kind == NodeKind.Table ? tableSide.GetValueOrDefault(x.Node.Id) : module.Contains(x.Node.Id)))
                .DistinctBy(x => x.Node.Id)
                .OrderBy(x => x.Node.Name, StringComparer.Ordinal)
                .ToList();
            var owner = graph.GetNode(scope.First().Edge.Source);
            var ownerInside = module.Contains(owner.Id);
            var inside = participants.Where(p => p.Inside).ToList();
            var outside = participants.Where(p => !p.Inside).ToList();
            if (inside.Count == 0 && !ownerInside || outside.Count == 0 && ownerInside)
            {
                continue;
            }

            var edges = participants.Select(p => p.Edge.Id).Order(StringComparer.Ordinal).ToList();
            yield return new Finding(
                StableId.ForFinding("SL-EXT-002", [module.Name, scope.Key]),
                "SL-EXT-002",
                "Transaction would span two services",
                "distributed",
                Severity.Critical,
                Confidence.Medium,
                new FindingSubjects([owner.Id, .. participants.Select(p => p.Node.Id)], edges),
                [.. scope.Select(x => x.Occurrence.Evidence).Distinct().Order(StringComparer.Ordinal)],
                EvidenceMode.Conjunctive,
                $"{owner.Name} opens a transaction covering {Names(inside)} (moves to {module.Name}) and {Names(outside)} (stays)",
                "One local transaction keeps these changes atomic today. Once part of it lives in another service, a failure between the two halves leaves the data inconsistent unless the workflow is redesigned.",
                new SortedDictionary<string, object>(StringComparer.Ordinal)
                {
                    ["insideParticipants"] = inside.Count,
                    ["outsideParticipants"] = outside.Count,
                },
                ["Transactions are recognised by BeginTransaction*, TransactionScope, Commit* and Complete; ambient or framework-managed transactions are not seen."])
            {
                Assumptions = [$"{module.Name} gets its own database or connection."],
                Remediation = "Use a saga with compensating actions or an outbox, or move the boundary so the transaction stays inside one service.",
            };
        }
    }

    private static string Names(IEnumerable<(Edge Edge, Node Node, bool Inside)> participants)
    {
        var names = participants.Select(p => p.Node.Kind == NodeKind.Table ? $"table {p.Node.Name}" : p.Node.Name).ToList();
        return names.Count == 0 ? "nothing" : string.Join(", ", names);
    }

    private static IEnumerable<Finding> SharedTables(ArchitectureGraph graph, ModuleBoundary module, IReadOnlyList<(TableUsage Usage, Node Table)> tables)
    {
        foreach (var (usage, table) in tables.Where(t => t.Usage.Ownership == "shared"))
        {
            var bothWrite = usage.ModuleWriters.Count > 0 && usage.OutsideWriters.Count > 0;
            var edges = graph.Edges.Where(e => e.Target == table.Id && e.Kind is EdgeKind.Reads or EdgeKind.Writes && !module.IsTest(e.Source)).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
            yield return new Finding(
                StableId.ForFinding("SL-EXT-003", [module.Name, table.Id]),
                "SL-EXT-003",
                $"Table {table.Name} is shared across the boundary",
                "data",
                bothWrite ? Severity.Critical : Severity.Major,
                edges.Min(e => e.Confidence),
                new FindingSubjects([table.Id], [.. edges.Select(e => e.Id)]),
                [.. edges.SelectMany(e => e.Occurrences).Select(o => o.Evidence).Distinct().Order(StringComparer.Ordinal)],
                EvidenceMode.Disjunctive,
                $"{module.Name} uses {table.Name} ({Access(usage.ModuleReaders, usage.ModuleWriters)}), and so does the rest of the system ({Access(usage.OutsideReaders, usage.OutsideWriters)})",
                bothWrite
                    ? "Both sides write this table. After extraction one of them has to own it, and the other must go through an API or events."
                    : "Only one side writes this table. The other side reads it directly, so it will need an API, a replicated read model or a published event.",
                new SortedDictionary<string, object>(StringComparer.Ordinal)
                {
                    ["moduleAccessors"] = usage.ModuleReaders.Union(usage.ModuleWriters).Count(),
                    ["outsideAccessors"] = usage.OutsideReaders.Union(usage.OutsideWriters).Count(),
                },
                ["Only EF Core DbSet access is detected. Raw SQL, stored procedures and other data access are not."])
            {
                Remediation = bothWrite
                    ? $"Pick one owner for {table.Name}; route the other side's writes through that owner."
                    : $"Expose {table.Name} through the owning service or publish changes as events.",
            };
        }
    }

    private static string Access(IReadOnlyList<string> readers, IReadOnlyList<string> writers) =>
        writers.Count > 0 ? $"writes from {string.Join(", ", writers)}" : $"reads from {string.Join(", ", readers)}";

    private static Finding? CircularDependency(ArchitectureGraph graph, ModuleBoundary module, IReadOnlyList<Edge> codeEdges)
    {
        var into = codeEdges.Where(e => !module.Contains(e.Source) && module.Contains(e.Target)).ToList();
        var outOf = codeEdges.Where(e => module.Contains(e.Source) && !module.Contains(e.Target)).ToList();
        var outOfToCallers = outOf.Where(o => into.Exists(i => SameComponent(graph, i.Source, o.Target))).ToList();
        if (into.Count == 0 || outOfToCallers.Count == 0)
        {
            return null;
        }

        var edges = into.Concat(outOfToCallers).Select(e => e.Id).Distinct().Order(StringComparer.Ordinal).ToList();
        return new Finding(
            StableId.ForFinding("SL-EXT-004", [module.Name]),
            "SL-EXT-004",
            "Extracted service and the rest of the system would call each other",
            "distributed",
            Severity.Major,
            codeEdges.Where(e => edges.Contains(e.Id)).Min(e => e.Confidence),
            new FindingSubjects([], edges),
            [.. into.Concat(outOfToCallers).Select(e => e.Occurrences[0].Evidence).Distinct().Order(StringComparer.Ordinal).Take(50)],
            EvidenceMode.Conjunctive,
            $"{module.Name} depends on {string.Join(", ", outOfToCallers.Select(e => graph.GetNode(e.Target).Name).Distinct().Take(5))}, which depend on {module.Name}",
            "A two-way dependency between services means neither can be deployed or fail independently.",
            new SortedDictionary<string, object>(StringComparer.Ordinal) { ["inbound"] = into.Count, ["outboundToCallers"] = outOfToCallers.Count },
            [])
        {
            Remediation = "Invert one direction with an interface owned by the caller, or replace it with events.",
        };
    }

    private static Node? HostOf(ArchitectureGraph graph, ModuleBoundary module) =>
        graph.Nodes
            .Where(n => n.Attributes.GetValueOrDefault("isCompositionRoot") is true && module.Contains(n.Id) && !module.IsTest(n.Id))
            .OrderBy(n => n.Id, StringComparer.Ordinal)
            .FirstOrDefault();

    private static Finding HostTarget(ArchitectureGraph graph, ModuleBoundary module, Node host)
    {
        var hosts = graph.Nodes
            .Where(n => n.Attributes.GetValueOrDefault("isCompositionRoot") is true)
            .Select(n => graph.AncestorOrSelf(n, NodeKind.Project)?.Id)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var candidates = graph.Edges
            .Where(e => e.Kind == EdgeKind.Calls && e.Resolution == Resolution.Resolved && module.IsCode(e.Source) && module.IsCode(e.Target))
            .Select(e => (Source: ProjectOf(graph, e.Source), Target: ProjectOf(graph, e.Target)))
            .Where(p => p.Source is not null && p.Target is not null && p.Source != p.Target && !hosts.Contains(p.Target.Id))
            .GroupBy(p => p.Target!.Name, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Take(3)
            .Select(g => g.Key)
            .ToList();
        var entry = host.Name.EndsWith(".<Main>$", StringComparison.Ordinal) ? "its top-level statements" : host.Name;
        return new Finding(
            StableId.ForFinding("SL-EXT-005", [module.Name]),
            "SL-EXT-005",
            $"{module.Name} is a host, not a module",
            "migration",
            Severity.Minor,
            Confidence.High,
            new FindingSubjects([host.Id], []),
            [.. host.Evidence],
            EvidenceMode.Disjunctive,
            candidates.Count > 0
                ? $"{module.Name} contains the application's entry point ({entry}) and nothing calls into it, so extracting it moves the composition root rather than a module. Modules that other projects call: {string.Join(", ", candidates)}"
                : $"{module.Name} contains the application's entry point ({entry}) and nothing calls into it, so extracting it moves the composition root rather than a module.",
            "A host wires up and starts the application. It is already the outermost layer, so the results for this cut describe how the host calls everything else, not what a new service boundary would cost.",
            new SortedDictionary<string, object>(StringComparer.Ordinal) { ["inbound"] = 0 },
            [])
        {
            Remediation = candidates.Count > 0
                ? $"Run --extract on an application or domain module instead, such as {candidates[0]}."
                : "Run --extract on an application or domain module instead.",
        };
    }

    private static Node? ProjectOf(ArchitectureGraph graph, string id) =>
        graph.TryGetNode(id, out var node) ? graph.AncestorOrSelf(node, NodeKind.Project) : null;

    private static bool SameComponent(ArchitectureGraph graph, string a, string b)
    {
        var projectA = graph.TryGetNode(a, out var nodeA) ? graph.AncestorOrSelf(nodeA, NodeKind.Project)?.Id : null;
        var projectB = graph.TryGetNode(b, out var nodeB) ? graph.AncestorOrSelf(nodeB, NodeKind.Project)?.Id : null;
        return projectA is not null && projectA == projectB;
    }

    private static List<(TableUsage Usage, Node Table)> TableUsages(ArchitectureGraph graph, ModuleBoundary module) =>
        [.. graph.Edges
            .Where(e => e.Kind is EdgeKind.Reads or EdgeKind.Writes && !module.IsTest(e.Source))
            .GroupBy(e => e.Target, StringComparer.Ordinal)
            .Select(g =>
            {
                var table = graph.GetNode(g.Key);
                List<string> Names(bool inside, EdgeKind kind) =>
                    [.. g.Where(e => e.Kind == kind && module.Contains(e.Source) == inside).Select(e => graph.GetNode(e.Source).Name).Distinct().Order(StringComparer.Ordinal)];
                return (new TableUsage(table.Name, Names(true, EdgeKind.Reads), Names(true, EdgeKind.Writes), Names(false, EdgeKind.Reads), Names(false, EdgeKind.Writes)), table);
            })
            .Where(t => t.Item1.Ownership != "stays")
            .OrderBy(t => t.Item1.Table, StringComparer.Ordinal)];

    private static IReadOnlyList<string> ContractTypes(ArchitectureGraph graph, ModuleBoundary module, IReadOnlyList<Edge> codeEdges) =>
        [.. codeEdges
            .Where(e => !module.Contains(e.Source) && module.Contains(e.Target))
            .Select(e => graph.GetNode(e.Target))
            .Select(n => n.Kind == NodeKind.Method && n.ParentId is not null ? graph.GetNode(n.ParentId) : n)
            .Select(n => n.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)];
}
