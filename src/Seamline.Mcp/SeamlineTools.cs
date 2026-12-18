using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using Seamline.Discovery;
using Seamline.Distributed;
using Seamline.Drift;
using Seamline.Findings;
using Seamline.Governance;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;
using Seamline.Migration;
using Seamline.Runtime;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Seamline.Mcp;

public sealed class SeamlineTools(SnapshotStore store)
{
    private readonly ConcurrentDictionary<string, ExtractionReport> _assessed = new(StringComparer.Ordinal);

    private const string SnapshotParameter = "Snapshot id from list_snapshots. Defaults to the latest snapshot.";

    private static readonly JsonSerializerOptions Json = new(SeamlineJson.Options) { WriteIndented = false };

    private static readonly HashSet<EdgeKind> CodeKinds = [EdgeKind.Calls, EdgeKind.References, EdgeKind.Inherits, EdgeKind.Implements, EdgeKind.DependsOn, EdgeKind.Reads, EdgeKind.Writes];

    [McpServerTool(Name = "list_snapshots", Title = "List snapshots", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lists the analysis snapshots available to this server, newest first.")]
    public string ListSnapshots() =>
        Serialize(store.List().Select(m => new { Id = m.SnapshotId, m.Input, m.Mode, m.CreatedAt }));

    [McpServerTool(Name = "get_overview", Title = "Snapshot overview", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Summarises a snapshot: how much of the code was analysed and resolved, graph size, findings by rule and severity, and coupling metrics per project. Start here.")]
    public string GetOverview([Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var coverage = s.Coverage;
        return Serialize(new
        {
            Snapshot = Describe(s.Manifest),
            Coverage = new
            {
                ProjectsLoaded = $"{coverage.Projects.Loaded}/{coverage.Projects.Total}",
                FailedProjects = coverage.Projects.Failed.Select(f => new { f.Project, f.Reason }),
                coverage.CompilationErrors,
                ReferencesResolved = Math.Round(coverage.References.ResolvedRatio, 3),
                UnresolvedByReason = coverage.References.UnresolvedByReason,
                coverage.Limitations,
            },
            Graph = new
            {
                Nodes = Count(s.Graph.Nodes.Select(n => WireName.Of(n.Kind))),
                Edges = Count(s.Graph.Edges.Select(e => WireName.Of(e.Kind))),
            },
            Findings = new
            {
                Total = s.Findings.Findings.Count,
                BySeverity = Count(s.Findings.Findings.Select(f => WireName.Of(f.Severity))),
                ByRule = Count(s.Findings.Findings.Select(f => f.RuleId)),
            },
            Projects = s.Metrics.Projects.Select(p => new
            {
                p.Name,
                Ca = p.AfferentCoupling,
                Ce = p.EfferentCoupling,
                I = Math.Round(p.Instability, 2),
                A = Math.Round(p.Abstractness, 2),
                D = Math.Round(p.DistanceFromMainSequence, 2),
                p.Types,
            }),
        });
    }

    [McpServerTool(Name = "list_findings", Title = "List findings", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lists findings, most severe first. Each finding has an id to pass to get_finding for evidence and remediation.")]
    public string ListFindings(
        [Description("Only this rule, for example SL-CYCLE-002 or SL-DATA-001.")] string? rule = null,
        [Description("Lowest severity to include: info, minor, major or critical.")] string? minSeverity = null,
        [Description("Only findings whose subjects include this node id or name.")] string? subject = null,
        [Description("Maximum number of findings to return.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var floor = minSeverity is null ? Severity.Info : ParseWire<Severity>(minSeverity, "minSeverity");
        var subjectIds = subject is null ? null : ResolveNodes(s.Graph, subject).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var matches = s.Findings.Findings
            .Where(f => rule is null || string.Equals(f.RuleId, rule, StringComparison.OrdinalIgnoreCase))
            .Where(f => f.Severity >= floor)
            .Where(f => subjectIds is null || f.Subjects.Nodes.Any(subjectIds.Contains) || f.Subjects.Edges.Any(e => s.Graph.FindEdge(e) is { } edge && (subjectIds.Contains(edge.Source) || subjectIds.Contains(edge.Target))))
            .ToList();
        return Serialize(new
        {
            Total = matches.Count,
            Findings = matches.Take(Clamp(limit)).Select(f => new { f.Id, f.RuleId, f.Severity, f.Confidence, f.Title, f.Message }),
        });
    }

    [McpServerTool(Name = "get_finding", Title = "Explain a finding", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Returns one finding with its explanation, the source locations that prove it, assumptions, limitations and suggested remediation.")]
    public string GetFinding(
        [Description("Finding id from list_findings or assess_extraction.")] string id,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var finding = s.Findings.Findings.FirstOrDefault(f => f.Id == id)
            ?? _assessed.Values.Where(r => r.SnapshotId == s.Manifest.SnapshotId).SelectMany(r => r.Findings).FirstOrDefault(f => f.Id == id)
            ?? ExtractionFindings(s).FirstOrDefault(f => f.Id == id)
            ?? throw new McpException($"No finding with id '{id}'. Use list_findings to see ids.");
        return Serialize(new
        {
            finding.Id,
            finding.RuleId,
            finding.Title,
            finding.Category,
            finding.Severity,
            finding.Confidence,
            finding.Message,
            finding.Explanation,
            finding.Remediation,
            finding.Assumptions,
            finding.Limitations,
            finding.Metrics,
            Subjects = finding.Subjects.Nodes.Select(n => s.Graph.TryGetNode(n, out var node) ? Brief(s.Graph, node) : new NodeBrief(n, "unknown", n, null, null)),
            finding.EvidenceMode,
            Evidence = finding.Evidence.Select(e => s.Graph.FindEvidence(e)).OfType<Evidence>().Take(25).Select(e => new
            {
                e.Category,
                e.Method,
                Location = e.Location?.ToString(),
                e.Subject,
            }),
            EvidenceCount = finding.Evidence.Count,
        });
    }

    [McpServerTool(Name = "find_nodes", Title = "Find code elements", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Searches projects, namespaces, types, methods and tables by name. Use it to get the exact id or name to pass to other tools.")]
    public string FindNodes(
        [Description("Part of the name, case-insensitive. For methods the name is Type.Method.")] string query,
        [Description("Only this kind: project, namespace, class, interface, method or table.")] string? kind = null,
        [Description("Maximum number of results.")] int limit = 25,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var wanted = kind is null ? (NodeKind?)null : ParseWire<NodeKind>(kind, "kind");
        var matches = s.Graph.Nodes
            .Where(n => n.Kind is not (NodeKind.Workspace or NodeKind.Solution or NodeKind.Assembly or NodeKind.UnresolvedSymbol))
            .Where(n => wanted is null || n.Kind == wanted)
            .Where(n => n.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Name.Length)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .ThenBy(n => n.Id, StringComparer.Ordinal)
            .ToList();
        return Serialize(new { Total = matches.Count, Nodes = matches.Take(Clamp(limit)).Select(n => Brief(s.Graph, n)) });
    }

    [McpServerTool(Name = "get_dependencies", Title = "Dependencies of an element", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lists what an element depends on, or what depends on it. Edges from members are rolled up to the same level as the element, so a project lists projects and a class lists types.")]
    public string GetDependencies(
        [Description("Node id or name, for example Shop.Orders or OrderService.")] string node,
        [Description("outgoing (what it uses) or incoming (what uses it).")] string direction = "outgoing",
        [Description("Maximum number of dependencies.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var focus = ResolveNode(s.Graph, node);
        var outgoing = direction.ToUpperInvariant() switch
        {
            "OUTGOING" or "OUT" => true,
            "INCOMING" or "IN" => false,
            _ => throw new McpException("direction must be outgoing or incoming."),
        };
        var level = focus.Kind == NodeKind.Interface ? NodeKind.Class : focus.Kind;
        var groups = s.Graph.Edges
            .Where(e => CodeKinds.Contains(e.Kind) && e.Resolution == Resolution.Resolved)
            .Where(e => Within(s.Graph, outgoing ? e.Source : e.Target, focus.Id) && !Within(s.Graph, outgoing ? e.Target : e.Source, focus.Id))
            .GroupBy(e => RollUp(s.Graph, outgoing ? e.Target : e.Source, level).Id, StringComparer.Ordinal)
            .Select(g => new
            {
                Node = Brief(s.Graph, s.Graph.GetNode(g.Key)),
                Kinds = g.Select(e => e.Kind).Distinct().Order().ToList(),
                Edges = g.Count(),
                Sites = g.Sum(e => e.Weight),
                InLoop = g.Any(e => e.Occurrences.Exists(o => o.Context?.LoopDepth > 0)),
                InTransaction = g.Any(e => e.Occurrences.Exists(o => o.Context?.TransactionScope is not null)),
                Confidence = g.Min(e => e.Confidence),
            })
            .OrderByDescending(x => x.Sites)
            .ThenBy(x => x.Node.Name, StringComparer.Ordinal)
            .ToList();
        return Serialize(new { Node = Brief(s.Graph, focus), Direction = outgoing ? "outgoing" : "incoming", Total = groups.Count, Dependencies = groups.Take(Clamp(limit)) });
    }

    [McpServerTool(Name = "explain_dependency", Title = "Why A depends on B", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lists the concrete code edges from one element to another, with source locations and loop or transaction context. Use it to see why a project, namespace or type depends on another.")]
    public string ExplainDependency(
        [Description("The dependent element: node id or name.")] string from,
        [Description("The dependency: node id or name.")] string to,
        [Description("Maximum number of edges.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var source = ResolveNode(s.Graph, from);
        var target = ResolveNode(s.Graph, to);
        var edges = s.Graph.Edges
            .Where(e => CodeKinds.Contains(e.Kind) && Within(s.Graph, e.Source, source.Id) && Within(s.Graph, e.Target, target.Id))
            .OrderByDescending(e => e.Weight)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();
        return Serialize(new
        {
            From = Brief(s.Graph, source),
            To = Brief(s.Graph, target),
            Total = edges.Count,
            Edges = edges.Take(Clamp(limit)).Select(e => new
            {
                e.Id,
                e.Kind,
                Source = s.Graph.GetNode(e.Source).Name,
                Target = s.Graph.GetNode(e.Target).Name,
                e.Confidence,
                e.Weight,
                Sites = e.Occurrences.Take(5).Select(o => new
                {
                    Location = o.Location?.ToString(),
                    o.Context?.LoopDepth,
                    o.Context?.LoopKinds,
                    o.Context?.TransactionScope,
                }),
            }),
        });
    }

    [McpServerTool(Name = "get_metrics", Title = "Coupling metrics", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Returns coupling metrics. For projects and namespaces: afferent (Ca) and efferent (Ce) coupling, instability I, abstractness A and distance from the main sequence D. For types: fan-in and fan-out.")]
    public string GetMetrics(
        [Description("project, namespace or type.")] string level = "project",
        [Description("Maximum number of rows, highest coupling first.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        object rows = level.ToUpperInvariant() switch
        {
            "PROJECT" => s.Metrics.Projects.OrderByDescending(m => m.AfferentCoupling + m.EfferentCoupling).ThenBy(m => m.Name, StringComparer.Ordinal).Take(Clamp(limit)),
            "NAMESPACE" => s.Metrics.Namespaces.OrderByDescending(m => m.AfferentCoupling + m.EfferentCoupling).ThenBy(m => m.Name, StringComparer.Ordinal).Take(Clamp(limit)),
            "TYPE" => s.Metrics.Types.OrderByDescending(m => m.FanIn + m.FanOut).ThenBy(m => m.Name, StringComparer.Ordinal).Take(Clamp(limit)),
            _ => throw new McpException("level must be project, namespace or type."),
        };
        return Serialize(rows);
    }

    [McpServerTool(Name = "assess_extraction", Title = "Assess extracting a service", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Assesses moving a project or namespace into its own service. Reports calls in loops that would become network N+1s, transactions that would span two services, tables shared across the boundary, two-way dependencies and the contract the new service would need. It also models the distributed result for each entry point: remote calls per request, added latency, availability of the request path, and how many entry points fail if the new service is down. The model's assumptions can be overridden and are echoed back.")]
    public string AssessExtraction(
        [Description("Project name or namespace prefix to extract, for example Shop.Inventory.")] string module,
        [Description("Network round trip in milliseconds at p50. Default 2.")] double? roundTripMs = null,
        [Description("Network round trip in milliseconds at p99. Default 25.")] double? roundTripP99Ms = null,
        [Description("How many times each loop is assumed to run. Default 10.")] int? loopIterations = null,
        [Description("Availability of each service, between 0 and 1. Default 0.9995.")] double? serviceAvailability = null,
        [Description("Probability that a single remote call fails, between 0 and 1. Default 0.0001.")] double? callFailureRate = null,
        [Description("Added latency per request above which SL-DIST-001 is raised, in milliseconds. Default 100.")] double? latencyBudgetMs = null,
        [Description("Request path availability below which SL-DIST-002 is raised, between 0 and 1. Default 0.999.")] double? availabilityTarget = null,
        [Description("Maximum number of boundary calls and entry points listed.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var boundary = ModuleBoundary.Resolve(s.Graph, module)
            ?? throw new McpException($"No project or namespace named '{module}'. Use find_nodes with kind project or namespace.");
        var defaults = NetworkAssumptions.Default;
        var assumptions = new NetworkAssumptions
        {
            RoundTripMs = Positive(roundTripMs ?? defaults.RoundTripMs, nameof(roundTripMs)),
            RoundTripP99Ms = Positive(roundTripP99Ms ?? defaults.RoundTripP99Ms, nameof(roundTripP99Ms)),
            LoopIterations = (int)Positive(loopIterations ?? defaults.LoopIterations, nameof(loopIterations)),
            ServiceAvailability = Probability(serviceAvailability ?? defaults.ServiceAvailability, nameof(serviceAvailability)),
            CallFailureRate = Probability(callFailureRate ?? defaults.CallFailureRate, nameof(callFailureRate)),
            LatencyBudgetMs = Positive(latencyBudgetMs ?? defaults.LatencyBudgetMs, nameof(latencyBudgetMs)),
            AvailabilityTarget = Probability(availabilityTarget ?? defaults.AvailabilityTarget, nameof(availabilityTarget)),
        };
        var report = _assessed.GetOrAdd(
            $"{s.Manifest.SnapshotId}|{boundary.MatchedBy}|{boundary.Name}|{assumptions}",
            _ => ExtractionImpactAnalyzer.Analyze(s.Graph, boundary, s.Manifest.SnapshotId, assumptions));
        var distributed = report.Distributed;
        return Serialize(new
        {
            report.Module,
            report.MatchedBy,
            report.Summary,
            Readiness = report.Plan is { } plan ? new { plan.Readiness.Score, plan.Readiness.Band, plan.Readiness.Blockers } : null,
            Findings = report.Findings.Select(f => new { f.Id, f.RuleId, f.Severity, f.Confidence, f.Title, f.Message, f.Remediation }),
            Distributed = new
            {
                distributed.Assumptions,
                distributed.BlastRadius,
                distributed.EntryPoints,
                distributed.AffectedEntryPoints,
                Entries = distributed.Entries.Take(Clamp(limit)),
                distributed.Limitations,
            },
            report.Tables,
            report.ContractTypes,
            InboundTotal = report.Inbound.Count,
            Inbound = report.Inbound.Take(Clamp(limit)),
            OutboundTotal = report.Outbound.Count,
            Outbound = report.Outbound.Take(Clamp(limit)),
        });
    }

    [McpServerTool(Name = "get_candidate_boundaries", Title = "Candidate module boundaries", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Suggests candidate module or service boundaries by clustering types (Louvain) on code dependencies, shared tables and, when the snapshot was analysed with --history, files that change together in git. For each candidate: cohesion, core types, namespaces, tables it owns or shares, and which candidates it depends on. Also lists namespaces split across candidates and coarser or finer alternatives. Pass candidate to list its member types. These are technical boundaries to discuss, not validated bounded contexts.")]
    public string GetCandidateBoundaries(
        [Description("Name of one candidate to describe in full, including its member types.")] string? candidate = null,
        [Description("Granularity; lower gives fewer, larger candidates. When set, boundaries are recomputed from the graph without git history.")] double? resolution = null,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var stored = Path.Combine(s.Directory, "boundaries.json");
        BoundaryReport report;
        if (resolution is null && File.Exists(stored))
        {
            using var stream = File.OpenRead(stored);
            report = JsonSerializer.Deserialize<BoundaryReport>(stream, SeamlineJson.Options)
                ?? throw new McpException("boundaries.json is empty.");
        }
        else
        {
            var value = resolution ?? 1.0;
            if (value is <= 0 or > 10)
            {
                throw new McpException("resolution must be greater than 0 and at most 10.");
            }

            report = BoundaryDiscovery.Discover(s.Graph, s.Manifest.SnapshotId, options: new DiscoveryOptions(value));
        }

        if (candidate is not null)
        {
            return Serialize(report.Candidates.FirstOrDefault(c => string.Equals(c.Name, candidate, StringComparison.OrdinalIgnoreCase))
                ?? throw new McpException($"No candidate named '{candidate}'. Candidates: {string.Join(", ", report.Candidates.Select(c => c.Name))}."));
        }

        return Serialize(new
        {
            report.Resolution,
            report.Modularity,
            report.Inputs,
            Candidates = report.Candidates.Select(c => new
            {
                c.Name,
                c.Types,
                c.Cohesion,
                c.Confidence,
                c.Core,
                c.Namespaces,
                c.Tables,
                c.SharedTables,
                c.DependsOn,
                c.UsedBy,
            }),
            Unclustered = report.Unclustered.Select(m => m.Name),
            report.NamespaceSplits,
            report.SharedTables,
            report.Alternatives,
            report.Caveat,
        });
    }

    [McpServerTool(Name = "check_policy", Title = "Check the architecture policy", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Evaluates the repository's architecture policy (YAML or JSON rules such as layer isolation, allowed dependencies, table ownership, forbidden packages and no cycles) against a snapshot and lists the violations with evidence, after applying the policy's exemptions. Use it before proposing a change that adds a dependency.")]
    public string CheckPolicy(
        [Description("Policy file, relative to the folder that holds .seamline. Defaults to seamline.policy.yaml.")] string? policy = null,
        [Description("Maximum number of violations to return.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var repository = Path.GetDirectoryName(store.Root)!;
        var path = Path.GetFullPath(Path.Combine(repository, policy ?? "seamline.policy.yaml"));
        if (!path.StartsWith(repository + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path))
        {
            throw new McpException($"No policy file at {Path.GetRelativePath(repository, path)}. Pass the path of a policy inside {repository}.");
        }

        PolicyResult result;
        try
        {
            var (parsed, hash) = PolicyLoader.Load(path);
            result = PolicyEvaluator.Evaluate(s.Graph, parsed, hash, DateOnly.FromDateTime(DateTime.UtcNow));
        }
        catch (PolicyException ex)
        {
            throw new McpException(ex.Message);
        }

        return Serialize(new
        {
            Policy = Path.GetRelativePath(repository, path),
            result.PolicyHash,
            result.Rules,
            Total = result.Findings.Count,
            result.Exempted,
            Violations = result.Findings.Take(Clamp(limit)).Select(f => new
            {
                f.Id,
                f.RuleId,
                f.Severity,
                f.Title,
                f.Message,
                Locations = f.Evidence.Select(id => s.Graph.FindEvidence(id)?.Location?.ToString()).OfType<string>().Distinct().Take(5),
                f.Remediation,
            }),
        });
    }

    [McpServerTool(Name = "diff_snapshots", Title = "Architecture drift", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Compares two snapshots and reports architectural drift: project and namespace dependencies added or removed, new table access, findings and cycles introduced or resolved, coupling changes per project, and projects, namespaces, types and tables added or removed. Defaults to the latest snapshot against the one before it.")]
    public string DiffSnapshots(
        [Description("Snapshot id to compare from. Defaults to the snapshot before head.")] string? @base = null,
        [Description("Snapshot id to compare to. Defaults to the latest.")] string? head = null,
        [Description("Maximum number of items per list.")] int limit = 50)
    {
        var after = Load(head);
        Snapshot before;
        try
        {
            before = @base is null
                ? store.Load(store.List().FirstOrDefault(m => m.SnapshotId != after.Manifest.SnapshotId && m.CreatedAt <= after.Manifest.CreatedAt)?.SnapshotId
                    ?? throw new SnapshotNotFoundException("There is only one snapshot, so there is nothing to compare with."))
                : store.Load(@base);
        }
        catch (SnapshotNotFoundException ex)
        {
            throw new McpException(ex.Message);
        }

        var report = DriftAnalyzer.Compare(State(before), State(after));
        var n = Clamp(limit);
        return Serialize(new
        {
            Base = report.Base.SnapshotId,
            Head = report.Head.SnapshotId,
            report.Summary,
            AddedDependencies = report.AddedDependencies.Take(n),
            RemovedDependencies = report.RemovedDependencies.Take(n),
            AddedTableAccess = report.AddedTableAccess.Take(n),
            NewFindings = report.NewFindings.Take(n),
            ResolvedFindings = report.ResolvedFindings.Take(n),
            MetricChanges = report.MetricChanges.Take(n),
            AddedElements = report.AddedElements.Take(n),
            RemovedElements = report.RemovedElements.Take(n),
            report.Notes,
        });
    }

    [McpServerTool(Name = "plan_migration", Title = "Plan a migration", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Scores how ready a project or namespace is to become its own service (code coupling, data ownership, transaction independence, runtime communication, test evidence, deployment independence) and proposes an incremental plan: preparation in the monolith, data separation, Strangler Fig extraction and cut-over, each step with its pattern, tasks, effort, rollback and observability. Without module, ranks every project that is not a host or a test project into a proposed extraction order. Uses default network assumptions; use assess_extraction to vary them.")]
    public string PlanMigration(
        [Description("Project name or namespace prefix to plan. Omit to rank all projects.")] string? module = null,
        [Description("Readiness weights as key=value, for example coupling=5. Keys: coupling, data, transactions, runtime, tests, deployment.")] string[]? weights = null,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        ReadinessWeights readiness;
        try
        {
            readiness = ReadinessWeights.Parse(weights ?? []);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }

        if (module is not null)
        {
            var boundary = ModuleBoundary.Resolve(s.Graph, module)
                ?? throw new McpException($"No project or namespace named '{module}'. Use find_nodes with kind project or namespace.");
            return Serialize(ExtractionImpactAnalyzer.Analyze(s.Graph, boundary, s.Manifest.SnapshotId, weights: readiness).Plan!);
        }

        var boundaries = MigrationCandidates.Projects(s.Graph).Select(p => ModuleBoundary.Resolve(s.Graph, p)!).ToList();
        var plans = boundaries.Select(b => ExtractionImpactAnalyzer.Analyze(s.Graph, b, s.Manifest.SnapshotId, weights: readiness).Plan!).ToList();
        return Serialize(new
        {
            Ranking = MigrationPlanner.Rank(plans, boundaries.ToDictionary(b => b.Name, b => b.MatchedBy, StringComparer.Ordinal)),
            Note = "Ordered by blockers, then readiness score. Call again with module for the full plan.",
        });
    }

    private static SnapshotState State(Snapshot snapshot) =>
        new(snapshot.Manifest.SnapshotId, snapshot.Manifest.Input, snapshot.Manifest.CreatedAt, snapshot.Graph, snapshot.Findings.Findings, snapshot.Coverage);

    private static double Positive(double value, string name) =>
        value > 0 ? value : throw new McpException($"{name} must be greater than zero.");

    private static double Probability(double value, string name) =>
        value is >= 0 and <= 1 ? value : throw new McpException($"{name} must be between 0 and 1.");

    private static IEnumerable<Finding> ExtractionFindings(Snapshot snapshot) =>
        Directory.EnumerateFiles(snapshot.Directory, "extraction-*.json")
            .Select(path =>
            {
                using var stream = File.OpenRead(path);
                return JsonSerializer.Deserialize<ExtractionReport>(stream, SeamlineJson.Options);
            })
            .OfType<ExtractionReport>()
            .SelectMany(r => r.Findings);

    [McpServerTool(Name = "get_runtime_evidence", Title = "Runtime evidence from traces", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Returns what OpenTelemetry traces showed for this snapshot, when it was analyzed with --traces: services and the calls between them with p50 and p99 latency, method calls the static graph missed, tables seen at runtime, long synchronous call chains and the measured network round trip, which can be passed to assess_extraction as roundTripMs and roundTripP99Ms.")]
    public string GetRuntimeEvidence(
        [Description("Maximum number of rows in each list.")] int limit = 50,
        [Description(SnapshotParameter)] string? snapshot = null)
    {
        var s = Load(snapshot);
        var path = Path.Combine(s.Directory, "runtime.json");
        if (!File.Exists(path))
        {
            throw new McpException($"Snapshot {s.Manifest.SnapshotId} has no runtime evidence. Run 'seamline analyze --traces <otlp.json>' to add it.");
        }

        using var stream = File.OpenRead(path);
        var report = JsonSerializer.Deserialize<RuntimeReport>(stream, SeamlineJson.Options)
            ?? throw new McpException($"{path} is empty.");
        var take = Clamp(limit);
        return Serialize(new
        {
            report.Inputs,
            report.Calibration,
            Services = report.Services.Take(take),
            ServiceCalls = report.ServiceCalls.Take(take),
            report.MethodCallsObserved,
            report.MethodCallsConfirmed,
            MethodCallsNotInStaticGraph = report.MethodCallsNotInStaticGraph.Take(take),
            Tables = report.Tables.Take(take),
            Chains = report.Chains.Take(take),
            Findings = report.Findings.Take(take).Select(f => new { f.Id, f.RuleId, f.Severity, f.Confidence, f.Title, f.Message, f.Remediation }),
            report.Limitations,
        });
    }

    private Snapshot Load(string? snapshot)
    {
        try
        {
            return store.Load(snapshot);
        }
        catch (SnapshotNotFoundException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    private static Node ResolveNode(ArchitectureGraph graph, string reference)
    {
        var matches = ResolveNodes(graph, reference);
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new McpException($"Nothing named '{reference}'. Use find_nodes to search."),
            _ => throw new McpException($"'{reference}' matches {matches.Count} elements; pass one of these ids: "
                + string.Join("; ", matches.Take(10).Select(n => $"{n.Id} ({WireName.Of(n.Kind)} {n.Key})"))),
        };
    }

    private static List<Node> ResolveNodes(ArchitectureGraph graph, string reference)
    {
        if (graph.TryGetNode(reference, out var byId))
        {
            return [byId];
        }

        var candidates = graph.Nodes.Where(n => n.Kind is not (NodeKind.UnresolvedSymbol or NodeKind.Assembly)).ToList();
        var exact = candidates.Where(n => n.Name == reference).ToList();
        if (exact.Count == 0)
        {
            exact = [.. candidates.Where(n => string.Equals(n.Name, reference, StringComparison.OrdinalIgnoreCase))];
        }

        if (exact.Count == 0)
        {
            exact = [.. candidates.Where(n => n.Key.EndsWith(":" + reference, StringComparison.Ordinal) || n.Key.Contains(":" + reference + "(", StringComparison.Ordinal))];
        }

        if (exact.Count > 1 && exact.Exists(n => n.Kind == NodeKind.Project))
        {
            exact = [.. exact.Where(n => n.Kind == NodeKind.Project)];
        }

        return [.. exact.OrderBy(n => n.Kind).ThenBy(n => n.Id, StringComparer.Ordinal)];
    }

    private static bool Within(ArchitectureGraph graph, string nodeId, string ancestorId)
    {
        if (nodeId == ancestorId)
        {
            return true;
        }

        return graph.TryGetNode(nodeId, out var node) && graph.Ancestors(node).Any(a => a.Id == ancestorId);
    }

    private static Node RollUp(ArchitectureGraph graph, string nodeId, NodeKind level)
    {
        var node = graph.GetNode(nodeId);
        if (level == NodeKind.Class)
        {
            return graph.Ancestors(node).Prepend(node).LastOrDefault(n => n.Kind is NodeKind.Class or NodeKind.Interface) ?? node;
        }

        return graph.AncestorOrSelf(node, level) ?? node;
    }

    private static NodeBrief Brief(ArchitectureGraph graph, Node node) => new(
        node.Id,
        WireName.Of(node.Kind),
        node.Name,
        node.Kind == NodeKind.Project ? null : graph.AncestorOrSelf(node, NodeKind.Project)?.Name,
        node.Locations.FirstOrDefault()?.ToString());

    private static object Describe(SnapshotManifest manifest) => new { Id = manifest.SnapshotId, manifest.Input, manifest.Mode, manifest.CreatedAt };

    private static SortedDictionary<string, int> Count(IEnumerable<string> values) =>
        new(values.GroupBy(v => v, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), StringComparer.Ordinal);

    private static int Clamp(int limit) => Math.Clamp(limit, 1, 500);

    private static T ParseWire<T>(string value, string parameter) where T : struct, Enum =>
        Enum.GetValues<T>().Cast<T?>().FirstOrDefault(v => string.Equals(WireName.Of(v!.Value), value.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException($"{parameter} must be one of: {string.Join(", ", Enum.GetValues<T>().Select(v => WireName.Of(v)))}.");

    private static string Serialize(object value) => JsonSerializer.Serialize(value, value.GetType(), Json);

    private sealed record NodeBrief(string Id, string Kind, string Name, string? Project, string? Location);
}
