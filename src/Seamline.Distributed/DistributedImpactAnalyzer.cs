using System.Globalization;
using static System.FormattableString;
using Seamline.Findings;
using Seamline.Graph.Model;
using Level = Seamline.Graph.Model.Confidence;

namespace Seamline.Distributed;

public sealed record RemoteCall(string Caller, string Callee, string? Location, double CallsPerRequest, int LoopDepth);

public sealed record EntryImpact(
    string Id,
    string Entry,
    string Component,
    double RemoteCalls,
    double SequentialRoundTrips,
    double AddedLatencyP50Ms,
    double AddedLatencyP99Ms,
    double Availability,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<RemoteCall> TopCalls);

public sealed record BlastRadius(string Service, int FailingEntryPoints, int EntryPoints, double Share, IReadOnlyDictionary<string, int> ByComponent, IReadOnlyList<string> Examples);

public sealed record DistributedImpact(
    NetworkAssumptions Assumptions,
    int EntryPoints,
    int AffectedEntryPoints,
    BlastRadius BlastRadius,
    IReadOnlyList<EntryImpact> Entries,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<string> Limitations);

public static class DistributedImpactAnalyzer
{
    private const double Cap = 1_000_000;
    private const int KeptCalls = 10;

    public static readonly IReadOnlyList<string> Limitations =
    [
        "These are model estimates from static call sites, not measurements.",
        "Every call site is assumed to run once per invocation, so calls in branches are counted as if both branches run.",
        "Each loop is assumed to run the configured number of iterations. Recursive calls are counted once.",
        "Calls are assumed sequential unless they are in a Parallel loop. Task.WhenAll and other fan-out are not detected.",
        "Calls through an interface stop at the interface member, so remote calls made by its implementations are not followed.",
        "Startup code in Main is not a request. Minimal API handlers are entry points of their own, and route group prefixes are not added to their routes.",
        "Loops that poll until cancellation or a timer tick, as in hosted services, are treated as schedules, not as loops.",
        "Availability is relative to today: the monolith's own availability is left out, and failures are assumed independent with no retries.",
    ];

    public static DistributedImpact Analyze(
        ArchitectureGraph graph,
        Func<string, string?> componentOf,
        string service,
        string scope,
        NetworkAssumptions assumptions)
    {
        var walker = new Walker(graph, componentOf, assumptions);
        var callers = graph.Edges
            .Where(e => e.Kind == EdgeKind.Calls && e.Resolution == Resolution.Resolved && componentOf(e.Source) is not null && e.Source != e.Target)
            .Select(e => e.Target)
            .ToHashSet(StringComparer.Ordinal);
        var entries = graph.Nodes
            .Where(n => IsOperation(n) && componentOf(n.Id) is not null && !callers.Contains(n.Id) && n.Attributes.GetValueOrDefault("isCompositionRoot") is not true)
            .OrderBy(n => n.Id, StringComparer.Ordinal)
            .ToList();

        var impacts = new List<(EntryImpact Impact, Node Node, Walker.Cost Cost)>();
        foreach (var entry in entries)
        {
            var cost = walker.Of(entry.Id);
            if (cost.Calls <= 0)
            {
                continue;
            }

            var component = componentOf(entry.Id)!;
            var dependsOn = cost.Components.Where(c => c != component).Order(StringComparer.Ordinal).ToList();
            var availability = Math.Pow(assumptions.ServiceAvailability, dependsOn.Count) * Math.Pow(1 - assumptions.CallFailureRate, cost.Calls);
            var impact = new EntryImpact(
                entry.Id,
                entry.Name,
                component,
                Round(cost.Calls, 1),
                Round(cost.Rounds, 1),
                Round(cost.Rounds * assumptions.RoundTripMs, 1),
                Round(cost.Rounds * assumptions.RoundTripP99Ms, 1),
                Round(availability, 6),
                dependsOn,
                [.. cost.Sites.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).Take(5).Select(s => walker.Describe(s.Key, s.Value))]);
            impacts.Add((impact, entry, cost));
        }

        impacts = [.. impacts.OrderByDescending(i => i.Impact.SequentialRoundTrips).ThenBy(i => i.Impact.Entry, StringComparer.Ordinal).ThenBy(i => i.Impact.Id, StringComparer.Ordinal)];
        var outside = entries.Where(e => componentOf(e.Id) != service).ToList();
        var failing = impacts.Where(i => i.Impact.Component != service && i.Impact.DependsOn.Contains(service)).ToList();
        var blast = new BlastRadius(
            service,
            failing.Count,
            outside.Count,
            outside.Count == 0 ? 0 : Round((double)failing.Count / outside.Count, 3),
            new SortedDictionary<string, int>(failing.GroupBy(f => ProjectOf(graph, f.Node)).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), StringComparer.Ordinal),
            [.. failing.Take(10).Select(f => f.Impact.Entry)]);

        var findings = new List<Finding>();
        findings.AddRange(impacts.Where(i => i.Impact.AddedLatencyP50Ms > assumptions.LatencyBudgetMs).Select(i => Latency(graph, walker, scope, assumptions, i.Impact, i.Cost)));
        findings.AddRange(impacts.Where(i => i.Impact.Availability < assumptions.AvailabilityTarget).Select(i => Availability(walker, scope, assumptions, i.Impact, i.Cost)));
        if (failing.Count > 0)
        {
            findings.Add(Blast(walker, scope, blast, failing.Select(f => f.Cost)));
        }

        return new DistributedImpact(
            assumptions,
            entries.Count,
            impacts.Count,
            blast,
            [.. impacts.Select(i => i.Impact)],
            [.. findings.OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal)],
            Limitations);
    }

    internal static bool IsOperation(Node node) => node.Kind == NodeKind.Method && node.Subkind == "method";

    private static Finding Latency(ArchitectureGraph graph, Walker walker, string scope, NetworkAssumptions assumptions, EntryImpact impact, Walker.Cost cost)
    {
        var looped = impact.TopCalls.Any(c => c.LoopDepth > 0);
        return new Finding(
            StableId.ForFinding("SL-DIST-001", [scope, impact.Id]),
            "SL-DIST-001",
            "Extraction would add network latency beyond the budget",
            "distributed",
            impact.AddedLatencyP50Ms > 10 * assumptions.LatencyBudgetMs ? Severity.Critical : Severity.Major,
            walker.Confidence(cost),
            new FindingSubjects([impact.Id], Walker.Edges(cost)),
            walker.Evidence(cost),
            EvidenceMode.Conjunctive,
            Invariant($"{impact.Entry} would make {impact.SequentialRoundTrips:0.#} sequential network round trips: about {impact.AddedLatencyP50Ms:0.#} ms added at p50, up to {impact.AddedLatencyP99Ms:0.#} ms if each hits p99"),
            looped
                ? Invariant($"Most of the round trips come from calls inside loops. Today they are in-process and cost microseconds; across a network each one waits for a reply, so latency grows with the size of the collection. Budget: {assumptions.LatencyBudgetMs:0.#} ms.")
                : Invariant($"Each cross-service call waits for a network reply. Added together they exceed the {assumptions.LatencyBudgetMs:0.#} ms budget."),
            new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["addedLatencyP50Ms"] = impact.AddedLatencyP50Ms,
                ["addedLatencyP99Ms"] = impact.AddedLatencyP99Ms,
                ["remoteCalls"] = impact.RemoteCalls,
                ["sequentialRoundTrips"] = impact.SequentialRoundTrips,
            },
            Limitations)
        {
            Assumptions = [Invariant($"{assumptions.RoundTripMs:0.##} ms per round trip at p50 and {assumptions.RoundTripP99Ms:0.##} ms at p99."), Invariant($"Loops run {assumptions.LoopIterations} times.")],
            Remediation = looped
                ? "Batch the calls in the loop into one request, or move the loop to the side that owns the data."
                : "Combine the calls into one coarser operation, cache the result, or call the services in parallel.",
        };
    }

    private static Finding Availability(Walker walker, string scope, NetworkAssumptions assumptions, EntryImpact impact, Walker.Cost cost) => new(
        StableId.ForFinding("SL-DIST-002", [scope, impact.Id]),
        "SL-DIST-002",
        "Request path would fall below the availability target",
        "distributed",
        impact.Availability < 1 - 10 * (1 - assumptions.AvailabilityTarget) ? Severity.Critical : Severity.Major,
        walker.Confidence(cost),
        new FindingSubjects([impact.Id], Walker.Edges(cost)),
        walker.Evidence(cost),
        EvidenceMode.Conjunctive,
        Invariant($"{impact.Entry} would succeed {Percent(impact.Availability)} of the time, below the {Percent(assumptions.AvailabilityTarget)} target. It depends synchronously on {string.Join(", ", impact.DependsOn)} and makes {impact.RemoteCalls:0.#} remote calls per request"),
        Invariant($"A synchronous request path is only as available as the product of everything it calls. That is {Percent(assumptions.ServiceAvailability)} for each service, and {Percent(1 - assumptions.CallFailureRate)} for each call. That is about {MinutesPerMonth(impact.Availability):0} minutes of failed requests a month that the in-process version does not have."),
        new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["availability"] = impact.Availability,
            ["minutesDownPerMonth"] = Round(MinutesPerMonth(impact.Availability), 1),
            ["remoteCalls"] = impact.RemoteCalls,
        },
        Limitations)
    {
        Assumptions = [$"Each service is up {Percent(assumptions.ServiceAvailability)} of the time.", $"Each call fails independently with probability {Percent(assumptions.CallFailureRate)}, with no retries."],
        Remediation = "Cut the number of synchronous calls on this path, add a fallback or cache for when the service is down, or make the interaction asynchronous.",
    };

    private static Finding Blast(Walker walker, string scope, BlastRadius blast, IEnumerable<Walker.Cost> costs)
    {
        var all = costs.ToList();
        var edges = all.SelectMany(Walker.Edges).Distinct().Order(StringComparer.Ordinal).Take(50).ToList();
        return new Finding(
            StableId.ForFinding("SL-DIST-003", [scope]),
            "SL-DIST-003",
            $"An outage of {blast.Service} would fail requests elsewhere",
            "distributed",
            blast.Share >= 0.5 ? Severity.Critical : blast.Share >= 0.2 ? Severity.Major : Severity.Minor,
            Level.Medium,
            new FindingSubjects([], edges),
            [.. all.SelectMany(walker.Evidence).Distinct().Order(StringComparer.Ordinal).Take(50)],
            EvidenceMode.Disjunctive,
            $"If {blast.Service} is down, {blast.FailingEntryPoints} of {blast.EntryPoints} entry points outside it ({Percent(blast.Share)}) fail, because they call it synchronously: {string.Join(", ", blast.Examples.Take(5))}",
            "Today these operations share one process, so they fail together or not at all. After extraction, an outage, deployment or slowdown in the new service spreads to every caller that waits on it.",
            new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["entryPoints"] = blast.EntryPoints,
                ["failingEntryPoints"] = blast.FailingEntryPoints,
                ["share"] = blast.Share,
            },
            ["Entry points are operations with no in-process callers, such as controller actions, handlers and jobs. Callers wired up only through reflection or DI conventions are not seen."])
        {
            Assumptions = ["Callers wait for the response, with no timeout, fallback or circuit breaker."],
            Remediation = $"Give the callers a fallback or cached answer, or replace the synchronous calls into {blast.Service} with events where the caller does not need the answer straight away.",
        };
    }

    private static string ProjectOf(ArchitectureGraph graph, Node node) =>
        graph.AncestorOrSelf(node, NodeKind.Project)?.Name ?? "unknown";

    private static string Percent(double ratio) => (ratio * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";

    private static double MinutesPerMonth(double availability) => (1 - availability) * 30 * 24 * 60;

    private static double Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    private sealed class Walker(ArchitectureGraph graph, Func<string, string?> componentOf, NetworkAssumptions assumptions)
    {
        private readonly Dictionary<string, Cost> _memo = new(StringComparer.Ordinal);
        private readonly HashSet<string> _active = new(StringComparer.Ordinal);
        private readonly ILookup<string, Edge> _calls = graph.Edges
            .Where(e => e.Kind == EdgeKind.Calls && e.Resolution == Resolution.Resolved && componentOf(e.Source) is not null && componentOf(e.Target) is not null)
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .ToLookup(e => e.Source, StringComparer.Ordinal);

        public sealed record Cost(double Calls, double Rounds, IReadOnlySet<string> Components, IReadOnlyDictionary<string, double> Sites)
        {
            public static readonly Cost Zero = new(0, 0, new HashSet<string>(), new Dictionary<string, double>());
        }

        public Cost Of(string method)
        {
            if (_memo.TryGetValue(method, out var known))
            {
                return known;
            }

            if (!_active.Add(method))
            {
                return Cost.Zero;
            }

            double calls = 0;
            double rounds = 0;
            var components = new HashSet<string>(StringComparer.Ordinal);
            var sites = new Dictionary<string, double>(StringComparer.Ordinal);
            var here = componentOf(method);
            foreach (var edge in _calls[method])
            {
                var target = graph.GetNode(edge.Target);
                var there = componentOf(edge.Target);
                var crossing = here != there && IsOperation(target);
                var below = Of(edge.Target);
                foreach (var occurrence in edge.Occurrences)
                {
                    var depth = occurrence.Context?.LoopDepth ?? 0;
                    var parallel = occurrence.Context?.LoopKinds.Contains("parallel") == true ? 1 : 0;
                    var times = Math.Pow(assumptions.LoopIterations, depth);
                    var sequential = Math.Pow(assumptions.LoopIterations, Math.Max(0, depth - parallel));
                    if (crossing)
                    {
                        calls += times;
                        rounds += sequential;
                        components.Add(there!);
                        sites[edge.Id] = sites.GetValueOrDefault(edge.Id) + times;
                    }

                    calls += times * below.Calls;
                    rounds += sequential * below.Rounds;
                    foreach (var (site, weight) in below.Sites)
                    {
                        sites[site] = sites.GetValueOrDefault(site) + times * weight;
                    }
                }

                components.UnionWith(below.Components);
            }

            _active.Remove(method);
            var kept = sites.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).Take(KeptCalls).ToDictionary(s => s.Key, s => Math.Min(s.Value, Cap), StringComparer.Ordinal);
            var cost = new Cost(Math.Min(calls, Cap), Math.Min(rounds, Cap), components, kept);
            _memo[method] = cost;
            return cost;
        }

        public RemoteCall Describe(string edgeId, double callsPerRequest)
        {
            var edge = graph.FindEdge(edgeId)!;
            var first = edge.Occurrences.OrderByDescending(o => o.Context?.LoopDepth ?? 0).FirstOrDefault();
            return new RemoteCall(
                graph.GetNode(edge.Source).Name,
                graph.GetNode(edge.Target).Name,
                first?.Location?.ToString(),
                Round(callsPerRequest, 1),
                first?.Context?.LoopDepth ?? 0);
        }

        public static IReadOnlyList<string> Edges(Cost cost) => [.. cost.Sites.Keys.Order(StringComparer.Ordinal)];

        public IReadOnlyList<string> Evidence(Cost cost) =>
            [.. cost.Sites.Keys.Select(graph.FindEdge).OfType<Edge>().SelectMany(e => e.Occurrences).Select(o => o.Evidence).Distinct().Order(StringComparer.Ordinal)];

        public Confidence Confidence(Cost cost)
        {
            var weakest = cost.Sites.Keys.Select(graph.FindEdge).OfType<Edge>().Select(e => e.Confidence).DefaultIfEmpty(Level.Medium).Min();
            return weakest < Level.Medium ? weakest : Level.Medium;
        }
    }
}
