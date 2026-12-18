using System.Globalization;
using Seamline.Findings;
using Seamline.Graph.Algorithms;
using Seamline.Graph.Model;

namespace Seamline.Runtime;

public sealed record RuntimeOptions(IReadOnlyDictionary<string, string>? ServiceMap = null, int ChainHopsThreshold = 3);

public static class RuntimeAnalyzer
{
    public static readonly EvidenceProducer Producer = new("opentelemetry", "1");

    private static readonly IReadOnlyList<string> KnownLimitations =
    [
        "Only code paths that ran while the traces were recorded are observed; absence of a call is not proof that it never happens.",
        "Spans are mapped to methods through the code.namespace and code.function attributes, and to tables through db.collection.name, db.sql.table or the first table in db.query.text.",
        "Services are matched to projects by name, ignoring case and punctuation, unless --service-map says otherwise.",
    ];

    public static RuntimeReport Analyze(ArchitectureGraph graph, string snapshotId, IReadOnlyList<ObservedSpan> spans, RuntimeOptions? options = null)
    {
        options ??= new RuntimeOptions();
        var bySpan = spans.ToDictionary(s => (s.TraceId, s.SpanId));
        var methods = new MethodIndex(graph);
        var projects = ServiceProjects(graph, spans, options.ServiceMap);

        var mapped = spans.Select(s => (Span: s, Method: methods.Find(s))).Where(x => x.Method is not null).ToDictionary(x => (x.Span.TraceId, x.Span.SpanId), x => x.Method!);

        var services = spans
            .GroupBy(s => s.Service, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new ObservedService(
                g.Key,
                projects.GetValueOrDefault(g.Key)?.Name,
                g.Count(),
                [.. g.Where(s => s.Kind is SpanKind.Server or SpanKind.Consumer).Select(s => s.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(25)]))
            .ToList();

        var crossings = new List<(ObservedSpan Client, ObservedSpan Server)>();
        foreach (var span in spans.Where(s => s.Kind is SpanKind.Server or SpanKind.Consumer && s.ParentSpanId is not null))
        {
            if (bySpan.TryGetValue((span.TraceId, span.ParentSpanId!), out var parent) && parent.Service != span.Service)
            {
                crossings.Add((parent, span));
            }
        }

        var staticProjects = ProjectDependencies(graph);
        var serviceCalls = crossings
            .GroupBy(c => (c.Client.Service, c.Server.Service))
            .Select(g =>
            {
                var durations = g.Select(c => c.Client.DurationMs).Order().ToList();
                var from = projects.GetValueOrDefault(g.Key.Item1);
                var to = projects.GetValueOrDefault(g.Key.Item2);
                return new ServiceCall(
                    g.Key.Item1,
                    g.Key.Item2,
                    g.Count(),
                    g.Count(c => c.Client.Error || c.Server.Error),
                    Round(Percentile(durations, 0.5)),
                    Round(Percentile(durations, 0.99)),
                    from is not null && to is not null && staticProjects.Contains((from.Id, to.Id)));
            })
            .OrderBy(c => c.From, StringComparer.Ordinal)
            .ThenBy(c => c.To, StringComparer.Ordinal)
            .ToList();

        var staticCalls = graph.Edges
            .Where(e => e.Kind == EdgeKind.Calls && e.Resolution == Resolution.Resolved)
            .Select(e => (e.Source, e.Target))
            .ToHashSet();
        var methodCalls = new Dictionary<(string Caller, string Callee), (int Calls, List<ObservedSpan> Spans)>();
        foreach (var span in spans.Where(s => s.ParentSpanId is not null))
        {
            if (!mapped.TryGetValue((span.TraceId, span.SpanId), out var callee))
            {
                continue;
            }

            var caller = NearestMappedAncestor(span, bySpan, mapped);
            if (caller is null || caller.Id == callee.Id)
            {
                continue;
            }

            var key = (caller.Id, callee.Id);
            var (calls, list) = methodCalls.GetValueOrDefault(key, (0, []));
            list.Add(span);
            methodCalls[key] = (calls + 1, list);
        }

        var confirmed = methodCalls.Keys.Count(k => staticCalls.Contains(k) || ReachableWithinType(graph, k.Caller, k.Callee, staticCalls));
        var missingCalls = methodCalls
            .Where(m => !staticCalls.Contains(m.Key) && !ReachableWithinType(graph, m.Key.Caller, m.Key.Callee, staticCalls))
            .OrderByDescending(m => m.Value.Calls)
            .ThenBy(m => graph.GetNode(m.Key.Caller).Name, StringComparer.Ordinal)
            .ToList();

        var tables = TableAccess(graph, spans, bySpan, mapped, projects);
        var chains = Chains(spans, bySpan, options.ChainHopsThreshold);
        var calibration = Calibrate(crossings);

        var findings = new List<Finding>();
        findings.AddRange(missingCalls.Select(m => MissingCall(graph, m.Key.Caller, m.Key.Callee, m.Value.Calls, m.Value.Spans)));
        findings.AddRange(serviceCalls.Where(c => !c.StaticDependency).Select(c => HiddenServiceCall(c, crossings)));
        findings.AddRange(tables.Where(t => !t.Static).Select(t => UnseenTable(graph, t, spans)));
        findings.AddRange(chains.Select(ChainFinding));
        foreach (var finding in findings)
        {
            foreach (var evidence in finding.Evidence)
            {
                graph.AddEvidence(new Evidence(evidence, EvidenceCategory.RuntimeObserved, "otel.span", Producer, null, evidence));
            }
        }

        return new RuntimeReport(
            $"urn:seamline:schema:runtime:{RuntimeReport.Version}",
            RuntimeReport.Version,
            snapshotId,
            new RuntimeInputs(spans.Select(s => s.TraceId).Distinct().Count(), spans.Count, services.Count, mapped.Count),
            services,
            serviceCalls,
            methodCalls.Count,
            confirmed,
            [.. missingCalls.Select(m => new MethodCall(graph.GetNode(m.Key.Caller).Name, graph.GetNode(m.Key.Callee).Name, m.Value.Calls, false))],
            tables,
            chains,
            calibration,
            [.. findings.OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal)],
            KnownLimitations);
    }

    private static Node? NearestMappedAncestor(ObservedSpan span, Dictionary<(string, string), ObservedSpan> bySpan, Dictionary<(string, string), Node> mapped)
    {
        var current = span;
        for (var depth = 0; depth < 64 && current.ParentSpanId is not null; depth++)
        {
            if (!bySpan.TryGetValue((current.TraceId, current.ParentSpanId), out var parent))
            {
                return null;
            }

            if (parent.Service != span.Service)
            {
                return null;
            }

            if (mapped.TryGetValue((parent.TraceId, parent.SpanId), out var method))
            {
                return method;
            }

            current = parent;
        }

        return null;
    }

    private static bool ReachableWithinType(ArchitectureGraph graph, string caller, string callee, HashSet<(string, string)> staticCalls)
    {
        var callerType = graph.TryGetNode(caller, out var c) ? c.ParentId : null;
        return staticCalls.Any(e => e.Item1 == caller && graph.TryGetNode(e.Item2, out var mid) && mid.ParentId == callerType && staticCalls.Contains((e.Item2, callee)));
    }

    private static Dictionary<string, Node> ServiceProjects(ArchitectureGraph graph, IReadOnlyList<ObservedSpan> spans, IReadOnlyDictionary<string, string>? map)
    {
        var projects = graph.Nodes.Where(n => n.Kind == NodeKind.Project).ToList();
        var result = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var service in spans.Select(s => s.Service).Distinct(StringComparer.Ordinal))
        {
            var name = map?.GetValueOrDefault(service);
            var project = name is not null
                ? projects.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                : projects.FirstOrDefault(p => Key(p.Name) == Key(service));
            if (project is not null)
            {
                result[service] = project;
            }
        }

        return result;
    }

    private static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static HashSet<(string, string)> ProjectDependencies(ArchitectureGraph graph) =>
        [.. Rollup.Derive(graph, Rollup.ToLevel(graph, NodeKind.Project), e => e.Kind is EdgeKind.DependsOn or EdgeKind.Calls or EdgeKind.References).Select(d => (d.Source, d.Target))];

    private static List<ObservedTableAccess> TableAccess(
        ArchitectureGraph graph,
        IReadOnlyList<ObservedSpan> spans,
        Dictionary<(string, string), ObservedSpan> bySpan,
        Dictionary<(string, string), Node> mapped,
        Dictionary<string, Node> projects)
    {
        var tables = graph.Nodes.Where(n => n.Kind == NodeKind.Table).ToList();
        var staticAccess = graph.Edges
            .Where(e => e.Kind is EdgeKind.Reads or EdgeKind.Writes)
            .Select(e => (Project: graph.TryGetNode(e.Source, out var s) ? graph.AncestorOrSelf(s, NodeKind.Project)?.Id : null, e.Target))
            .ToHashSet();

        return [.. spans
            .Where(s => s.Kind == SpanKind.Client && s.Attribute("db.system", "db.system.name") is not null)
            .Select(s => (Span: s, Table: TableName(s)))
            .Where(x => x.Table is not null)
            .GroupBy(x => (x.Span.Service, Table: x.Table!, Project: ProjectOf(graph, x.Span, bySpan, mapped) ?? projects.GetValueOrDefault(x.Span.Service)))
            .Select(g =>
            {
                var node = tables.FirstOrDefault(t => string.Equals(t.Name, g.Key.Table, StringComparison.OrdinalIgnoreCase));
                var known = node is not null && (g.Key.Project is null
                    ? staticAccess.Any(a => a.Target == node.Id)
                    : staticAccess.Contains((g.Key.Project.Id, node.Id)));
                var first = g.First().Span;
                return new ObservedTableAccess(
                    g.Key.Service,
                    g.Key.Project?.Name,
                    node?.Name ?? g.Key.Table,
                    first.Attribute("db.system", "db.system.name"),
                    first.Attribute("db.operation", "db.operation.name"),
                    g.Count(),
                    known);
            })
            .OrderBy(t => t.Table, StringComparer.Ordinal)
            .ThenBy(t => t.Service, StringComparer.Ordinal)];
    }

    private static Node? ProjectOf(ArchitectureGraph graph, ObservedSpan span, Dictionary<(string, string), ObservedSpan> bySpan, Dictionary<(string, string), Node> mapped)
    {
        var method = NearestMappedAncestor(span, bySpan, mapped);
        return method is null ? null : graph.AncestorOrSelf(method, NodeKind.Project);
    }

    private static string? TableName(ObservedSpan span)
    {
        var table = span.Attribute("db.collection.name", "db.sql.table", "db.mongodb.collection", "db.cosmosdb.container");
        if (table is not null)
        {
            return table;
        }

        var statement = span.Attribute("db.query.text", "db.statement");
        if (statement is null)
        {
            return null;
        }

        var words = statement.Split([' ', '\n', '\t', '(', ')', ','], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length - 1; i++)
        {
            if (words[i].ToUpperInvariant() is "FROM" or "INTO" or "UPDATE" or "JOIN")
            {
                return words[i + 1].Trim('"', '[', ']', '`', ';').Split('.')[^1];
            }
        }

        return null;
    }

    private static List<CallChain> Chains(IReadOnlyList<ObservedSpan> spans, Dictionary<(string, string), ObservedSpan> bySpan, int threshold)
    {
        var result = new Dictionary<string, CallChain>(StringComparer.Ordinal);
        foreach (var trace in spans.GroupBy(s => s.TraceId))
        {
            var root = trace.FirstOrDefault(s => s.ParentSpanId is null || !bySpan.ContainsKey((s.TraceId, s.ParentSpanId)));
            if (root is null)
            {
                continue;
            }

            foreach (var leaf in trace.Where(s => s.Kind is SpanKind.Server or SpanKind.Consumer))
            {
                var path = new List<string> { leaf.Service };
                var current = leaf;
                var synchronous = leaf.Kind == SpanKind.Server;
                while (current.ParentSpanId is not null && bySpan.TryGetValue((current.TraceId, current.ParentSpanId), out var parent))
                {
                    if (parent.Kind is SpanKind.Producer)
                    {
                        synchronous = false;
                    }

                    if (parent.Service != path[^1])
                    {
                        path.Add(parent.Service);
                    }

                    current = parent;
                }

                path.Reverse();
                var hops = path.Count - 1;
                if (!synchronous || hops < threshold)
                {
                    continue;
                }

                var key = string.Join(">", path);
                var chain = new CallChain(root.Name, path, hops, Round(root.DurationMs), root.TraceId);
                if (!result.TryGetValue(key, out var existing) || existing.DurationMs < chain.DurationMs)
                {
                    result[key] = chain;
                }
            }
        }

        return [.. result.Values.OrderByDescending(c => c.Hops).ThenBy(c => string.Join(">", c.Services), StringComparer.Ordinal)];
    }

    private static Calibration? Calibrate(List<(ObservedSpan Client, ObservedSpan Server)> crossings)
    {
        var overhead = crossings
            .Where(c => c.Client.Kind == SpanKind.Client && c.Server.Kind == SpanKind.Server)
            .Select(c => c.Client.DurationMs - c.Server.DurationMs)
            .Where(d => d >= 0)
            .Order()
            .ToList();
        if (overhead.Count == 0)
        {
            return null;
        }

        var p50 = Round(Percentile(overhead, 0.5));
        var p99 = Round(Percentile(overhead, 0.99));
        return new Calibration(
            overhead.Count,
            p50,
            p99,
            [string.Create(CultureInfo.InvariantCulture, $"rtt={Math.Max(0.01, p50)}"), string.Create(CultureInfo.InvariantCulture, $"rtt-p99={Math.Max(0.01, p99)}")]);
    }

    private static Finding MissingCall(ArchitectureGraph graph, string callerId, string calleeId, int calls, List<ObservedSpan> spans)
    {
        var caller = graph.GetNode(callerId);
        var callee = graph.GetNode(calleeId);
        var unresolved = graph.Edges.Any(e => e.Source == callerId && e.Resolution != Resolution.Resolved);
        return new Finding(
            StableId.ForFinding("SL-RUN-001", [callerId, calleeId]),
            "SL-RUN-001",
            "Runtime call missing from the static graph",
            "runtime",
            Severity.Minor,
            Confidence.High,
            new FindingSubjects([callerId, calleeId], []),
            EvidenceIds(spans),
            EvidenceMode.Disjunctive,
            $"{caller.Name} called {callee.Name} {Times(calls)} at runtime, but the static graph has no such call",
            unresolved
                ? $"{caller.Name} has calls that static analysis could not resolve, such as reflection, dynamic or a delegate. The traces show where one of them goes."
                : "The call goes through something static analysis does not follow, such as dependency injection of an implementation, middleware or an event handler.",
            new SortedDictionary<string, object>(StringComparer.Ordinal) { ["calls"] = calls, ["traces"] = spans.Select(s => s.TraceId).Distinct().Count() },
            [])
        {
            Remediation = "Treat this dependency as real when assessing boundaries. If it should not exist, it is easier to see and remove now that it has a name.",
        };
    }

    private static Finding HiddenServiceCall(ServiceCall call, List<(ObservedSpan Client, ObservedSpan Server)> crossings)
    {
        var spans = crossings.Where(c => c.Client.Service == call.From && c.Server.Service == call.To).Select(c => c.Client).ToList();
        return new Finding(
            StableId.ForFinding("SL-RUN-002", [call.From, call.To]),
            "SL-RUN-002",
            "Runtime dependency between services",
            "runtime",
            Severity.Minor,
            Confidence.High,
            new FindingSubjects([], []),
            EvidenceIds(spans),
            EvidenceMode.Disjunctive,
            string.Create(CultureInfo.InvariantCulture, $"{call.From} calls {call.To} over the network {Times(call.Calls)} (p50 {call.P50Ms:0.#} ms, p99 {call.P99Ms:0.#} ms, {(call.Errors == 1 ? "1 error" : $"{call.Errors} errors")}), which no code reference shows"),
            "Services that call each other over HTTP, gRPC or messaging have no compile-time dependency, so only runtime evidence shows this coupling.",
            new SortedDictionary<string, object>(StringComparer.Ordinal) { ["calls"] = call.Calls, ["errors"] = call.Errors },
            [])
        {
            Remediation = "Include this dependency in boundary and availability decisions, and give the call a timeout and a fallback.",
        };
    }

    private static Finding UnseenTable(ArchitectureGraph graph, ObservedTableAccess access, IReadOnlyList<ObservedSpan> spans)
    {
        var table = graph.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Table && n.Name == access.Table);
        var matching = spans.Where(s => s.Service == access.Service && string.Equals(TableName(s), access.Table, StringComparison.OrdinalIgnoreCase)).ToList();
        var who = access.Project ?? access.Service;
        return new Finding(
            StableId.ForFinding("SL-RUN-003", [who, access.Table]),
            "SL-RUN-003",
            "Table access invisible to static analysis",
            "data",
            Severity.Major,
            Confidence.High,
            new FindingSubjects(table is null ? [] : [table.Id], []),
            EvidenceIds(matching),
            EvidenceMode.Disjunctive,
            $"{who} accessed table {access.Table} {Times(access.Calls)} at runtime{(access.Operation is null ? string.Empty : $" ({access.Operation})")}, but static analysis saw no such access",
            "The access probably goes through raw SQL, a stored procedure or another data access library. Extraction and ownership analysis cannot see it, so shared-table risks may be understated.",
            new SortedDictionary<string, object>(StringComparer.Ordinal) { ["calls"] = access.Calls },
            [])
        {
            Remediation = $"Account for {who} as a user of {access.Table} when deciding who owns it.",
        };
    }

    private static Finding ChainFinding(CallChain chain) => new(
        StableId.ForFinding("SL-RUN-004", chain.Services),
        "SL-RUN-004",
        "Long synchronous call chain between services",
        "distributed",
        Severity.Major,
        Confidence.High,
        new FindingSubjects([], []),
        [$"otel:{chain.TraceId}"],
        EvidenceMode.Conjunctive,
        string.Create(CultureInfo.InvariantCulture, $"{chain.Entry} goes through {chain.Hops} synchronous service hops: {string.Join(" → ", chain.Services)} ({chain.DurationMs:0.#} ms in trace {chain.TraceId})"),
        "Every hop adds latency and multiplies the chance of failure. Long synchronous chains are a sign of a distributed monolith.",
        new SortedDictionary<string, object>(StringComparer.Ordinal) { ["hops"] = chain.Hops },
        [])
    {
        Remediation = "Collapse services that always call each other, cache what the chain fetches, or replace some hops with asynchronous messaging.",
    };

    private static List<string> EvidenceIds(IEnumerable<ObservedSpan> spans) =>
        [.. spans.Select(s => $"otel:{s.TraceId}/{s.SpanId}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(20)];

    private static string Times(int count) => count == 1 ? "once" : string.Create(CultureInfo.InvariantCulture, $"{count} times");

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static double Round(double value) => Math.Round(value, 2, MidpointRounding.ToEven);

    private sealed class MethodIndex(ArchitectureGraph graph)
    {
        private readonly Dictionary<string, Node?> _cache = new(StringComparer.Ordinal);
        private readonly List<Node> _methods = [.. graph.Nodes.Where(n => n.Kind == NodeKind.Method).OrderBy(n => n.Key, StringComparer.Ordinal)];

        public Node? Find(ObservedSpan span)
        {
            var ns = span.Attribute("code.namespace");
            var function = span.Attribute("code.function", "code.function.name");
            if (function is null)
            {
                return null;
            }

            var qualified = ns is null || function.StartsWith(ns + ".", StringComparison.Ordinal) ? function : $"{ns}.{function}";
            if (_cache.TryGetValue(qualified, out var cached))
            {
                return cached;
            }

            var match = _methods.FirstOrDefault(m => m.Key.Contains($"|M:{qualified}(", StringComparison.Ordinal) || m.Key.EndsWith($"|M:{qualified}", StringComparison.Ordinal));
            _cache[qualified] = match;
            return match;
        }
    }
}
