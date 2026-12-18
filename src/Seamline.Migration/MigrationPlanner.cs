using System.Globalization;
using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.Migration;

public static class MigrationPlanner
{
    private static readonly HashSet<EdgeKind> StructuralKinds = [EdgeKind.Calls, EdgeKind.References, EdgeKind.Inherits, EdgeKind.Implements];

    public static MigrationPlan Plan(ArchitectureGraph graph, ModuleBoundary module, ExtractionReport report, ReadinessWeights? weights = null)
    {
        var readiness = Assess(graph, module, report, weights ?? ReadinessWeights.Default);
        var steps = new List<PlanStep>();
        void Add(string phase, string title, string pattern, string why, IReadOnlyList<string> tasks, string effort, string rollback, string observability, IEnumerable<Finding> findings) =>
            steps.Add(new PlanStep(steps.Count + 1, phase, title, pattern, why, tasks, effort, rollback, observability, [.. findings.Select(f => f.Id)]));

        var byRule = report.Findings.ToLookup(f => f.RuleId, StringComparer.Ordinal);
        var name = report.Module;

        if (byRule["SL-EXT-005"].Any())
        {
            var host = byRule["SL-EXT-005"].First();
            Add("prepare", $"Pick a module instead of the host {name}", "Rescope", host.Message, [host.Remediation ?? "Choose an application or domain module."], "S", "Nothing to roll back.", "None.", [host]);
            return new MigrationPlan(name, readiness, steps, [], [host.Message], MigrationPlan.CaveatText);
        }

        var sharedProjects = SharedProjects(graph, module);
        if (sharedProjects.Count > 0 || module.MatchedBy != "project")
        {
            Add(
                "prepare",
                $"Move {name} into its own project",
                "Modular monolith",
                sharedProjects.Count > 0
                    ? $"{name} lives in {string.Join(", ", sharedProjects)} next to code that stays, so it cannot be built or deployed on its own."
                    : $"{name} is selected by namespace, so the compiler does not yet enforce its boundary.",
                [
                    $"Create a project for {name} and move its {report.Summary.ModuleTypes} types into it.",
                    "Reference the new project from the projects that use it; the compiler now lists every dependency that crosses the boundary.",
                    "Keep namespaces unchanged in this step so the move is a pure refactoring.",
                ],
                Effort(report.Summary.ModuleTypes, 10, 40),
                "Move the files back; nothing outside the solution changes.",
                "Build time and test results only.",
                []);
        }

        foreach (var cycle in byRule["SL-EXT-004"])
        {
            Add(
                "prepare",
                "Break the two-way dependency",
                "Dependency inversion",
                cycle.Message,
                [
                    cycle.Remediation ?? "Invert one direction with an interface owned by the caller.",
                    "Where the module only needs to tell the rest of the system that something happened, publish an in-process event instead of calling back.",
                ],
                Effort(Metric(cycle, "outboundToCallers"), 3, 10),
                "Revert the refactoring commit; behaviour is unchanged.",
                "None; this is an in-process change.",
                [cycle]);
        }

        if (report.Summary.InboundCallEdges > 0 || report.ContractTypes.Count > 0)
        {
            var contracts = report.ContractTypes.Take(8).ToList();
            Add(
                "prepare",
                $"Put an interface in front of {name}",
                "Branch by abstraction",
                $"{Count(report.Summary.InboundCallEdges, "call edge reaches", "call edges reach")} into {name} through {Count(report.ContractTypes.Count, "type", "types")}. They become the service's API, so they need a deliberate shape first.",
                [
                    $"Define the public contract for {string.Join(", ", contracts)}{(report.ContractTypes.Count > contracts.Count ? $" and {report.ContractTypes.Count - contracts.Count} more" : string.Empty)}, using data transfer objects instead of entities.",
                    "Route every caller through the interface, still with the in-process implementation behind it.",
                    "Add contract tests that the remote implementation will have to pass later.",
                ],
                Effort(report.ContractTypes.Count, 5, 15),
                "Callers still use the in-process implementation, so revert by inlining it.",
                $"Count calls per operation on the interface to learn the future service's traffic.",
                []);
        }

        var loops = byRule["SL-EXT-001"].ToList();
        if (loops.Count > 0)
        {
            Add(
                "prepare",
                "Replace chatty calls with batch operations",
                "Batch API",
                $"{Count(loops.Count, "boundary call runs", "boundary calls run")} inside loops and would each become a network round trip per item.",
                [.. loops.Take(6).Select(l => $"{l.Message}: {l.Remediation}")],
                Effort(loops.Count, 2, 6),
                "Keep the single-item operation until all callers use the batch one.",
                "Measure items per call on the batch operations.",
                loops);
        }

        foreach (var table in byRule["SL-EXT-003"])
        {
            var tableName = table.Title.Replace("Table ", string.Empty, StringComparison.Ordinal).Replace(" is shared across the boundary", string.Empty, StringComparison.Ordinal);
            var bothWrite = table.Severity == Severity.Critical;
            Add(
                "separate data",
                $"Give {tableName} a single owner",
                "Expand and contract",
                table.Message,
                [
                    bothWrite
                        ? $"Decide which side owns {tableName}. Add an operation on the owner for each write the other side makes."
                        : $"Add a query on the owner, or publish change events and build a read model, for the side that only reads {tableName}.",
                    "Expand: ship the new API or events while the old direct access still works.",
                    "Migrate the non-owning side to the new path, one caller at a time.",
                    $"Contract: remove the non-owner's direct access to {tableName}, then move the table to the owner's database or schema.",
                ],
                bothWrite ? "L" : "M",
                "Until the contract step, the old direct access still works; switch callers back.",
                $"Compare row counts or checksums of {tableName} and the read model while both exist.",
                [table]);
        }

        var transactions = byRule["SL-EXT-002"].ToList();
        if (transactions.Count > 0)
        {
            Add(
                "separate data",
                "Redesign transactions that span the boundary",
                "Saga with transactional outbox",
                $"{Count(transactions.Count, "local transaction", "local transactions")} would be split between two services.",
                [
                    .. transactions.Take(5).Select(t => t.Message),
                    "Model each as a saga: a local transaction per service, an outbox for the messages between them, and a compensating action for every step that can fail after another has committed.",
                    "Make every message handler idempotent.",
                ],
                Effort(transactions.Count * 3, 2, 6),
                "Keep the local transaction behind a feature flag until the saga has run cleanly in production.",
                "Track saga duration, compensations and stuck sagas; alert on outbox age.",
                transactions);
        }

        var distributed = report.Findings.Where(f => f.RuleId.StartsWith("SL-DIST", StringComparison.Ordinal)).ToList();
        var assumptions = report.Distributed.Assumptions;
        Add(
            "extract",
            $"Run {name} as a service behind the interface",
            "Strangler Fig",
            $"Calls can move one at a time, and each can move back, so the monolith keeps working throughout.",
            [
                $"Deploy {name} as its own service with an HTTP or gRPC implementation of the interface.",
                "Route callers to it behind a feature flag, read-only operations first, one caller at a time.",
                "Run old and new paths in parallel on read operations and compare results before moving writes.",
                $"Give every remote call a timeout below the {assumptions.LatencyBudgetMs:0} ms latency budget, retries only for idempotent operations, and a circuit breaker.",
                .. distributed.Take(3).Select(d => $"{d.Message}: {d.Remediation}"),
            ],
            Effort(report.Summary.InboundCallEdges + report.Summary.OutboundCallEdges, 10, 40),
            "Turn the feature flag off; traffic returns to the in-process implementation.",
            "Trace every remote call (OpenTelemetry), and watch latency per operation, error rate and the share of traffic on the new path.",
            distributed);

        Add(
            "cut over",
            "Remove the in-process path",
            "Decommission",
            "Once all traffic uses the service, the old path is dead code that hides new direct dependencies.",
            [
                $"Delete the in-process implementation and the project references to {name}.",
                $"Add a seamline check to CI so no new direct dependency on {name} can be merged.",
            ],
            "S",
            "Redeploy the previous release; the flag-based path still exists there.",
            "Confirm no traffic reached the old path for a full business cycle before deleting it.",
            []);

        var testing = new List<string>
        {
            "Contract tests on the interface, run against both the in-process and the remote implementation.",
        };
        switch (readiness.Factors.First(f => f.Key == "tests").Score)
        {
            case null:
                testing.Insert(0, $"Check that characterisation tests cover the public behaviour of {name} before moving anything; no test projects were analysed.");
                break;
            case < 0.5:
                testing.Insert(0, $"Write characterisation tests around the public behaviour of {name} before moving anything; few of its types are referenced by tests today.");
                break;
        }

        if (transactions.Count > 0)
        {
            testing.Add("Failure-injection tests for each saga: kill each participant between steps and check that compensations restore consistency.");
        }

        if (loops.Count > 0 || distributed.Count > 0)
        {
            testing.Add("Load tests on the entry points with the most remote calls, with realistic collection sizes and network latency.");
        }

        var risks = readiness.Blockers
            .Concat(distributed.Select(d => d.Message))
            .Distinct(StringComparer.Ordinal)
            .Take(8)
            .ToList();

        return new MigrationPlan(name, readiness, steps, testing, risks, MigrationPlan.CaveatText);
    }

    public static ReadinessAssessment Assess(ArchitectureGraph graph, ModuleBoundary module, ExtractionReport report, ReadinessWeights weights)
    {
        var findings = report.Findings;
        var factors = new List<ReadinessFactor>
        {
            Coupling(graph, module, findings, weights["coupling"]),
            Data(report, findings, weights["data"]),
            Transactions(findings, weights["transactions"]),
            Runtime(report, findings, weights["runtime"]),
            Tests(graph, module, weights["tests"]),
            Deployment(graph, module, report, findings, weights["deployment"]),
        };

        var scored = factors.Where(f => f.Score is not null && f.Weight > 0).ToList();
        var total = scored.Sum(f => f.Weight);
        var score = total == 0 ? 0 : (int)Math.Round(100 * scored.Sum(f => f.Score!.Value * f.Weight) / total, MidpointRounding.AwayFromZero);
        var blockers = findings.Where(f => f.Severity == Severity.Critical || f.RuleId == "SL-EXT-005").Select(f => f.Message).ToList();
        var band = blockers.Count > 0
            ? (score >= 50 ? "needs_preparation" : "not_ready")
            : score switch
            {
                >= 75 => "ready",
                >= 50 => "needs_preparation",
                _ => "not_ready",
            };

        return new ReadinessAssessment(
            score,
            band,
            factors,
            blockers,
            weights.Values,
            [
                "Scores are heuristics from static evidence, not a guarantee. Change the weights with --readiness-weight.",
                "Infrastructure, configuration and operational maturity are not visible in code and are not scored.",
            ]);
    }

    public static IReadOnlyList<RankedExtraction> Rank(IEnumerable<MigrationPlan> plans, IReadOnlyDictionary<string, string> matchedBy) =>
        [.. plans
            .OrderBy(p => p.Readiness.Blockers.Count)
            .ThenByDescending(p => p.Readiness.Score)
            .ThenBy(p => p.Module, StringComparer.Ordinal)
            .Select((p, i) => new RankedExtraction(i + 1, p.Module, matchedBy.GetValueOrDefault(p.Module, "module"), p.Readiness.Score, p.Readiness.Band, p.Readiness.Blockers, p.Steps.Count))];

    private static ReadinessFactor Coupling(ArchitectureGraph graph, ModuleBoundary module, IReadOnlyList<Finding> findings, double weight)
    {
        var (inside, crossing) = (0, 0);
        foreach (var edge in graph.Edges)
        {
            if (edge.Resolution != Resolution.Resolved || !StructuralKinds.Contains(edge.Kind) || !module.IsCode(edge.Source) || !module.IsCode(edge.Target))
            {
                continue;
            }

            var (source, target) = (module.Contains(edge.Source), module.Contains(edge.Target));
            if (source && target)
            {
                inside++;
            }
            else if (source || target)
            {
                crossing++;
            }
        }

        var cycle = findings.Where(f => f.RuleId == "SL-EXT-004").ToList();
        var cohesion = inside + crossing == 0 ? 1 : (double)inside / (inside + crossing);
        var score = cycle.Count > 0 ? cohesion / 2 : cohesion;
        return new ReadinessFactor(
            "coupling",
            "Code coupling",
            Round(score),
            weight,
            $"{Count(inside, "dependency stays", "dependencies stay")} inside the module and {Count(crossing, "crosses", "cross")} its boundary ({cohesion * 100:0}% internal).{(cycle.Count > 0 ? " The module and the rest of the system depend on each other, which halves the score." : string.Empty)}",
            [.. cycle.Select(f => f.Id)]);
    }

    private static ReadinessFactor Data(ExtractionReport report, IReadOnlyList<Finding> findings, double weight)
    {
        var shared = findings.Where(f => f.RuleId == "SL-EXT-003").ToList();
        if (report.Tables.Count == 0)
        {
            return new ReadinessFactor("data", "Data ownership", 1, weight, "The module uses no tables that Seamline can see.", []);
        }

        var penalty = shared.Sum(f => f.Severity == Severity.Critical ? 1.0 : 0.5);
        var owned = report.Tables.Count(t => t.Ownership == "moves_with_module");
        return new ReadinessFactor(
            "data",
            "Data ownership",
            Round(1 - (penalty / report.Tables.Count)),
            weight,
            $"{owned} of {Count(report.Tables.Count, "table", "tables")} {(owned == 1 ? "moves" : "move")} with the module; {shared.Count} shared, {shared.Count(f => f.Severity == Severity.Critical)} of them written from both sides.",
            [.. shared.Select(f => f.Id)]);
    }

    private static ReadinessFactor Transactions(IReadOnlyList<Finding> findings, double weight)
    {
        var split = findings.Where(f => f.RuleId == "SL-EXT-002").ToList();
        return new ReadinessFactor(
            "transactions",
            "Transaction independence",
            Round(1.0 / (1 + split.Count)),
            weight,
            split.Count == 0 ? "No local transaction would be split by the boundary." : $"{Count(split.Count, "local transaction", "local transactions")} would span both services.",
            [.. split.Select(f => f.Id)]);
    }

    private static ReadinessFactor Runtime(ExtractionReport report, IReadOnlyList<Finding> findings, double weight)
    {
        var s = report.Summary;
        var a = report.Distributed.Assumptions;
        var latency = s.WorstAddedLatencyMs <= a.LatencyBudgetMs ? 1 : a.LatencyBudgetMs / s.WorstAddedLatencyMs;
        var availability = s.WorstAvailability >= a.AvailabilityTarget ? 1 : Math.Max(0, 1 - ((a.AvailabilityTarget - s.WorstAvailability) / (1 - a.AvailabilityTarget)));
        var loops = 1.0 / (1 + s.CallsInLoops);
        var related = findings.Where(f => f.RuleId is "SL-EXT-001" || f.RuleId.StartsWith("SL-DIST", StringComparison.Ordinal)).ToList();
        return new ReadinessFactor(
            "runtime",
            "Runtime communication",
            Round((latency + availability + loops) / 3),
            weight,
            $"Worst added latency {s.WorstAddedLatencyMs:0.#} ms against a {a.LatencyBudgetMs:0} ms budget, worst path availability {s.WorstAvailability * 100:0.###}% against {a.AvailabilityTarget * 100:0.###}%, and {Count(s.CallsInLoops, "boundary call", "boundary calls")} inside loops.",
            [.. related.Select(f => f.Id)]);
    }

    private static ReadinessFactor Tests(ArchitectureGraph graph, ModuleBoundary module, double weight)
    {
        var hasTests = graph.Nodes.Any(n => n.Kind == NodeKind.Project && n.Attributes.GetValueOrDefault("isTest") is true);
        if (!hasTests)
        {
            return new ReadinessFactor("tests", "Test coverage evidence", null, weight, "No test projects were analysed, so test coverage is not scored.", []);
        }

        var types = graph.Nodes
            .Where(n => n.Kind is NodeKind.Class or NodeKind.Interface && module.Contains(n.Id) && !module.IsTest(n.Id) && TopLevel(graph, n))
            .Select(n => n.Id)
            .ToHashSet(StringComparer.Ordinal);
        var tested = graph.Edges
            .Where(e => e.Resolution == Resolution.Resolved && module.IsTest(e.Source) && module.Contains(e.Target) && !module.IsTest(e.Target))
            .Select(e => TopLevelType(graph, e.Target))
            .OfType<string>()
            .Where(types.Contains)
            .ToHashSet(StringComparer.Ordinal);
        var share = types.Count == 0 ? 0 : (double)tested.Count / types.Count;
        return new ReadinessFactor(
            "tests",
            "Test coverage evidence",
            Round(share),
            weight,
            $"Test projects reference {tested.Count} of the module's {Count(types.Count, "type", "types")} directly.",
            []);
    }

    private static ReadinessFactor Deployment(ArchitectureGraph graph, ModuleBoundary module, ExtractionReport report, IReadOnlyList<Finding> findings, double weight)
    {
        var host = findings.Where(f => f.RuleId == "SL-EXT-005").ToList();
        if (host.Count > 0)
        {
            return new ReadinessFactor("deployment", "Deployment independence", 0, weight, $"{report.Module} is the application's host.", [.. host.Select(f => f.Id)]);
        }

        var shared = SharedProjects(graph, module);
        var projects = module.Projects().Count;
        return shared.Count == 0
            ? new ReadinessFactor("deployment", "Deployment independence", 1, weight, projects == 1 ? "The module is a project of its own." : $"The module is {projects} projects that hold nothing else.", [])
            : new ReadinessFactor("deployment", "Deployment independence", 0.5, weight, $"The module shares {string.Join(", ", shared)} with code that stays, so it cannot be deployed on its own yet.", []);
    }

    private static List<string> SharedProjects(ArchitectureGraph graph, ModuleBoundary module) =>
        [.. module.Projects()
            .Where(p => graph.Nodes.Any(n => n.Kind is NodeKind.Class or NodeKind.Interface && !module.Contains(n.Id) && graph.AncestorOrSelf(n, NodeKind.Project)?.Id == p.Id))
            .Select(p => p.Name)];

    private static bool TopLevel(ArchitectureGraph graph, Node node) =>
        node.ParentId is null || !graph.TryGetNode(node.ParentId, out var parent) || parent.Kind is not (NodeKind.Class or NodeKind.Interface);

    private static string? TopLevelType(ArchitectureGraph graph, string id) =>
        graph.TryGetNode(id, out var node)
            ? graph.Ancestors(node).Prepend(node).LastOrDefault(n => n.Kind is NodeKind.Class or NodeKind.Interface)?.Id
            : null;

    private static int Metric(Finding finding, string key) =>
        finding.Metrics.TryGetValue(key, out var value) && value is int count ? count : 1;

    private static string Count(int count, string singular, string plural) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? singular : plural)}");

    private static string Effort(int size, int small, int medium) => size <= small ? "S" : size <= medium ? "M" : "L";

    private static double Round(double value) => Math.Round(Math.Clamp(value, 0, 1), 2, MidpointRounding.ToEven);
}
