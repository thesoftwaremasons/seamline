using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Seamline.Findings;
using Seamline.Findings.Rules;
using Seamline.Graph.Model;

namespace Seamline.Governance;

public sealed record PolicyResult(string PolicyHash, IReadOnlyList<Finding> Findings, int Exempted, IReadOnlyList<string> Rules);

public static class PolicyEvaluator
{
    public static readonly IReadOnlyDictionary<string, EdgeKind[]> Relationships = new SortedDictionary<string, EdgeKind[]>(StringComparer.Ordinal)
    {
        ["depends_on"] = [EdgeKind.DependsOn, EdgeKind.References, EdgeKind.Calls, EdgeKind.Inherits, EdgeKind.Implements, EdgeKind.Reads, EdgeKind.Writes],
        ["calls"] = [EdgeKind.Calls],
        ["references"] = [EdgeKind.References],
        ["inherits"] = [EdgeKind.Inherits],
        ["implements"] = [EdgeKind.Implements],
        ["reads"] = [EdgeKind.Reads],
        ["writes"] = [EdgeKind.Writes],
        ["uses_table"] = [EdgeKind.Reads, EdgeKind.Writes],
    };

    private static readonly ConcurrentDictionary<string, Regex> Globs = new(StringComparer.Ordinal);

    public static PolicyResult Evaluate(ArchitectureGraph graph, Policy policy, string policyHash, DateOnly today)
    {
        var context = new Context(graph);
        var findings = new List<Finding>();
        foreach (var rule in policy.Rules)
        {
            findings.AddRange(rule.Type == "no_cycles" ? Cycles(graph, context, rule) : Dependencies(graph, context, rule));
        }

        var exempted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (exemption, index) in policy.Exemptions.Select((e, i) => (e, i + 1)))
        {
            var expiry = PolicyLoader.Expiry(exemption);
            if (expiry is { } date && date < today)
            {
                findings.Add(Expired(exemption, index, date));
                continue;
            }

            var matched = findings
                .Where(f => f.RuleId == exemption.Rule && !exempted.Contains(f.Id) && Covers(context, exemption, f))
                .Select(f => f.Id)
                .ToList();
            if (matched.Count == 0)
            {
                findings.Add(Unused(exemption, index));
            }

            exempted.UnionWith(matched);
        }

        return new PolicyResult(
            policyHash,
            [.. findings.Where(f => !exempted.Contains(f.Id)).OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal)],
            exempted.Count,
            [.. policy.Rules.Select(r => r.Id)]);
    }

    public static bool Matches(ArchitectureGraph graph, Selector selector, Node node) => Matches(new Context(graph), selector, node);

    private static IEnumerable<Finding> Dependencies(ArchitectureGraph graph, Context context, PolicyRule rule)
    {
        var kinds = Relationships[rule.Relationship].ToHashSet();
        var only = rule.Action == "only";
        var violations = new Dictionary<(string Source, string Target), List<Edge>>();
        foreach (var edge in graph.Edges.Where(e => e.Resolution == Resolution.Resolved && kinds.Contains(e.Kind)).OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            if (!graph.TryGetNode(edge.Source, out var source) || !graph.TryGetNode(edge.Target, out var target) || !Matches(context, rule.Source!, source))
            {
                continue;
            }

            var violates = only
                ? context.InScope(target) && !Matches(context, rule.Target!, target) && !Matches(context, rule.Source!, target)
                : Matches(context, rule.Target!, target);
            if (!violates)
            {
                continue;
            }

            var key = (context.Unit(source).Id, context.Unit(target).Id);
            if (key.Item1 == key.Item2)
            {
                continue;
            }

            if (!violations.TryGetValue(key, out var list))
            {
                violations[key] = list = [];
            }

            list.Add(edge);
        }

        foreach (var ((sourceId, targetId), edges) in violations.OrderBy(v => v.Key.Source, StringComparer.Ordinal).ThenBy(v => v.Key.Target, StringComparer.Ordinal))
        {
            var source = graph.GetNode(sourceId);
            var target = graph.GetNode(targetId);
            var relation = string.Join(", ", edges.Select(e => WireName.Of(e.Kind)).Distinct().Order(StringComparer.Ordinal));
            var sites = edges.Sum(e => e.Weight);
            yield return new Finding(
                StableId.ForFinding(rule.Id, [sourceId, targetId]),
                rule.Id,
                rule.Title,
                "governance",
                ParseSeverity(rule.Severity),
                edges.Min(e => e.Confidence),
                new FindingSubjects([sourceId, targetId], [.. edges.Select(e => e.Id)]),
                [.. edges.SelectMany(e => e.Occurrences).Select(o => o.Evidence).Distinct().Order(StringComparer.Ordinal).Take(50)],
                EvidenceMode.Disjunctive,
                only
                    ? $"{Context.Label(source)} depends on {Context.Label(target)} ({relation}, {sites} {(sites == 1 ? "site" : "sites")}), outside what {rule.Title} allows"
                    : $"{Context.Label(source)} depends on {Context.Label(target)} ({relation}, {sites} {(sites == 1 ? "site" : "sites")}), which {rule.Title} forbids",
                only
                    ? $"Policy rule {rule.Id} allows {rule.Source} to depend only on {rule.Target}."
                    : $"Policy rule {rule.Id} forbids {rule.Source} from depending on {rule.Target}.",
                new SortedDictionary<string, object>(StringComparer.Ordinal) { ["sites"] = sites },
                [])
            {
                Remediation = rule.Description ?? "Remove the dependency, or record a reviewed exemption with a reason and an expiry date.",
            };
        }
    }

    private static IEnumerable<Finding> Cycles(ArchitectureGraph graph, Context context, PolicyRule rule)
    {
        var cycles = rule.Scope switch
        {
            "project" => CycleRule.Projects,
            "type" => CycleRule.Types,
            _ => CycleRule.Namespaces,
        };

        foreach (var cycle in cycles.Evaluate(graph))
        {
            var members = cycle.Subjects.Nodes.Select(graph.GetNode).ToList();
            if (rule.Source is { IsEmpty: false } within && !members.Exists(m => Matches(context, within, m)))
            {
                continue;
            }

            yield return cycle with
            {
                Id = StableId.ForFinding(rule.Id, cycle.Subjects.Nodes),
                RuleId = rule.Id,
                Title = rule.Title,
                Category = "governance",
                Severity = ParseSeverity(rule.Severity),
                Remediation = rule.Description ?? cycle.Remediation,
            };
        }
    }

    private static bool Covers(Context context, Exemption exemption, Finding finding)
    {
        if (exemption.Finding is not null)
        {
            return string.Equals(exemption.Finding, finding.Id, StringComparison.Ordinal);
        }

        var nodes = finding.Subjects.Nodes.Select(id => context.Graph.TryGetNode(id, out var n) ? n : null).OfType<Node>().ToList();
        if (nodes.Count == 0 || !Matches(context, exemption.Source!, nodes[0]))
        {
            return false;
        }

        return exemption.Target is null || exemption.Target.IsEmpty || nodes.Skip(1).Any(n => Matches(context, exemption.Target, n));
    }

    private static Finding Expired(Exemption exemption, int index, DateOnly expiry) => new(
        StableId.ForFinding("SL-GOV-001", [exemption.Rule, index.ToString(System.Globalization.CultureInfo.InvariantCulture), exemption.Expires!]),
        "SL-GOV-001",
        "Policy exemption expired",
        "governance",
        Severity.Minor,
        Confidence.Certain,
        new FindingSubjects([], []),
        [],
        EvidenceMode.Conjunctive,
        $"Exemption {index} from {exemption.Rule} ({exemption.Reason}) expired on {expiry:yyyy-MM-dd}, so the violations it covered count again",
        "Exemptions are temporary by design. Once one expires the policy applies in full.",
        new SortedDictionary<string, object>(StringComparer.Ordinal),
        [])
    {
        Remediation = "Fix the violations, or renew the exemption with a new date and a reason someone has reviewed.",
    };

    private static Finding Unused(Exemption exemption, int index) => new(
        StableId.ForFinding("SL-GOV-002", [exemption.Rule, index.ToString(System.Globalization.CultureInfo.InvariantCulture), exemption.Finding ?? exemption.Source?.ToString() ?? string.Empty]),
        "SL-GOV-002",
        "Policy exemption matches nothing",
        "governance",
        Severity.Info,
        Confidence.Certain,
        new FindingSubjects([], []),
        [],
        EvidenceMode.Conjunctive,
        $"Exemption {index} from {exemption.Rule} ({exemption.Reason}) no longer matches any violation",
        "The code it was written for has changed or the violation was fixed.",
        new SortedDictionary<string, object>(StringComparer.Ordinal),
        [])
    {
        Remediation = "Delete the exemption so it cannot hide a future violation.",
    };

    private static Severity ParseSeverity(string value) => Enum.Parse<Severity>(value, ignoreCase: true);

    private static bool Matches(Context context, Selector selector, Node node)
    {
        if (node.Kind == NodeKind.Project && selector.IsCodeLevel)
        {
            return false;
        }

        if (selector.Exclude is { } exclude && !exclude.IsEmpty && Matches(context, exclude, node))
        {
            return false;
        }

        return Field(selector.Project, context.Project(node))
            && Field(selector.Namespace, context.Namespace(node))
            && Field(selector.Type, context.TypeNames(node))
            && Field(selector.Table, node.Kind == NodeKind.Table ? [node.Name] : [])
            && Field(selector.Package, node.Kind == NodeKind.ExternalDependency ? [node.Name] : []);
    }

    private static bool Field(string? pattern, string? value) => Field(pattern, value is null ? [] : [value]);

    private static bool Field(string? pattern, IReadOnlyList<string> values) =>
        pattern is null || values.Any(v => Glob(pattern).IsMatch(v));

    private static Regex Glob(string pattern) => Globs.GetOrAdd(pattern, p =>
        new Regex("^" + Regex.Escape(p).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

    private sealed class Context(ArchitectureGraph graph)
    {
        public ArchitectureGraph Graph { get; } = graph;

        public string? Project(Node node) => node.Kind == NodeKind.Project ? node.Name : Graph.AncestorOrSelf(node, NodeKind.Project)?.Name;

        public string? Namespace(Node node) => Graph.AncestorOrSelf(node, NodeKind.Namespace)?.Name;

        public IReadOnlyList<string> TypeNames(Node node)
        {
            var type = TopType(node);
            if (type is null)
            {
                return [];
            }

            var colon = type.Key.IndexOf("|T:", StringComparison.Ordinal);
            return colon < 0 ? [type.Name] : [type.Name, type.Key[(colon + 3)..]];
        }

        public bool InScope(Node node) =>
            node.Kind is NodeKind.Table or NodeKind.ExternalDependency || (Project(node) is not null && node.Kind != NodeKind.UnresolvedSymbol);

        public Node Unit(Node node) => node.Kind is NodeKind.Table or NodeKind.ExternalDependency or NodeKind.Project ? node : TopType(node) ?? node;

        public static string Label(Node node) => node.Kind switch
        {
            NodeKind.Table => $"table {node.Name}",
            NodeKind.ExternalDependency => $"package {node.Name}",
            NodeKind.Project => $"project {node.Name}",
            _ => node.Name,
        };

        private Node? TopType(Node node) =>
            Graph.Ancestors(node).Prepend(node).LastOrDefault(n => n.Kind is NodeKind.Class or NodeKind.Interface);
    }
}
