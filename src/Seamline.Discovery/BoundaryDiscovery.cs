using Seamline.Graph.Algorithms;
using Seamline.Graph.Model;

namespace Seamline.Discovery;

public sealed record DiscoveryOptions(double Resolution = 1.0, double HistoryWeight = 1.0, int MinimumCoChanges = 2);

public static class BoundaryDiscovery
{
    private enum Source
    {
        Code,
        Data,
        History,
    }

    public static BoundaryReport Discover(ArchitectureGraph graph, string snapshotId, ChangeHistory? history = null, DiscoveryOptions? options = null)
    {
        options ??= new DiscoveryOptions();
        var model = Model.Build(graph, history, options);
        var primary = Louvain.Cluster(model.Vertices.Count, model.Edges, options.Resolution);
        var groups = Groups(model, primary);
        var names = Name(graph, model, groups);

        var candidateOf = new Dictionary<int, string>();
        var candidates = new List<(string Id, string Name, List<int> Vertices)>();
        foreach (var group in groups.Where(g => g.Count(v => model.IsType(v)) >= 2))
        {
            var id = StableId.Hash("b_", [.. group.Select(v => model.Vertices[v].Key).Order(StringComparer.Ordinal)]);
            candidates.Add((id, names[group], group));
            group.ForEach(v => candidateOf[v] = names[group]);
        }

        var report = candidates
            .Select(c => Describe(graph, model, c.Id, c.Name, c.Vertices, candidateOf))
            .OrderByDescending(c => c.Types)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

        var unclustered = groups
            .Where(g => g.Count(v => model.IsType(v)) < 2)
            .SelectMany(g => g.Where(model.IsType))
            .Select(v => Member(graph, model.Vertices[v]))
            .OrderBy(m => m.Namespace, StringComparer.Ordinal)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

        return new BoundaryReport(
            $"urn:seamline:schema:boundaries:{BoundaryReport.Version}",
            BoundaryReport.Version,
            snapshotId,
            options.Resolution,
            Round(primary.Modularity),
            model.Inputs,
            report,
            unclustered,
            NamespaceSplits(graph, model, candidateOf),
            SharedTables(model, candidateOf),
            [Alternative(graph, model, "coarser", options.Resolution / 2), Alternative(graph, model, "finer", options.Resolution * 2)],
            BoundaryReport.CaveatText);
    }

    private static List<List<int>> Groups(Model model, Partition partition) =>
        [.. Enumerable.Range(0, model.Vertices.Count)
            .GroupBy(v => partition.Community[v])
            .OrderBy(g => g.Key)
            .Select(g => g.ToList())];

    private static AlternativePartition Alternative(ArchitectureGraph graph, Model model, string label, double resolution)
    {
        var partition = Louvain.Cluster(model.Vertices.Count, model.Edges, resolution);
        var groups = Groups(model, partition).Where(g => g.Count(model.IsType) >= 2).ToList();
        var names = Name(graph, model, groups);
        return new AlternativePartition(
            label,
            resolution,
            Round(partition.Modularity),
            [.. groups
                .Select(g => new AlternativeCandidate(names[g], g.Count(model.IsType)))
                .OrderByDescending(c => c.Types)
                .ThenBy(c => c.Name, StringComparer.Ordinal)]);
    }

    private static CandidateBoundary Describe(ArchitectureGraph graph, Model model, string id, string name, List<int> vertices, Dictionary<int, string> candidateOf)
    {
        var inside = vertices.ToHashSet();
        var types = vertices.Where(model.IsType).Select(v => model.Vertices[v]).ToList();
        var members = types.Select(t => Member(graph, t))
            .OrderBy(m => m.Namespace, StringComparer.Ordinal)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

        var (internalCode, internalData, internalHistory, externalCode, externalData, externalHistory) = (0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
        var strength = new Dictionary<int, double>();
        foreach (var link in model.Links)
        {
            var (aIn, bIn) = (inside.Contains(link.A), inside.Contains(link.B));
            if (!aIn && !bIn)
            {
                continue;
            }

            if (aIn && bIn)
            {
                strength[link.A] = strength.GetValueOrDefault(link.A) + link.Weight;
                strength[link.B] = strength.GetValueOrDefault(link.B) + link.Weight;
            }

            switch (link.Source, aIn && bIn)
            {
                case (Source.Code, true): internalCode += link.Weight; break;
                case (Source.Data, true): internalData += link.Weight; break;
                case (Source.History, true): internalHistory += link.Weight; break;
                case (Source.Code, false): externalCode += link.Weight; break;
                case (Source.Data, false): externalData += link.Weight; break;
                default: externalHistory += link.Weight; break;
            }
        }

        var internalWeights = new LinkWeights(Round(internalCode), Round(internalData), Round(internalHistory));
        var externalWeights = new LinkWeights(Round(externalCode), Round(externalData), Round(externalHistory));
        var total = internalWeights.Total + externalWeights.Total;
        var cohesion = total == 0 ? 0 : Round(internalWeights.Total / total);

        var dependsOn = new Dictionary<string, double>(StringComparer.Ordinal);
        var usedBy = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (source, target, weight) in model.Dependencies)
        {
            if (inside.Contains(source) && !inside.Contains(target) && candidateOf.TryGetValue(target, out var other))
            {
                dependsOn[other] = dependsOn.GetValueOrDefault(other) + weight;
            }
            else if (inside.Contains(target) && !inside.Contains(source) && candidateOf.TryGetValue(source, out other))
            {
                usedBy[other] = usedBy.GetValueOrDefault(other) + weight;
            }
        }

        var accessed = model.TableAccess
            .Where(a => inside.Contains(a.Type))
            .Select(a => a.Table)
            .Distinct()
            .ToList();
        var shared = accessed
            .Where(t => model.TableAccess.Any(a => a.Table == t && !inside.Contains(a.Type)))
            .Select(t => model.Vertices[t].Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        return new CandidateBoundary(
            id,
            name,
            Rate(cohesion, types.Count),
            cohesion,
            types.Count,
            [.. vertices.Where(model.IsType)
                .OrderByDescending(v => strength.GetValueOrDefault(v))
                .ThenBy(v => model.Vertices[v].Key, StringComparer.Ordinal)
                .Take(3)
                .Select(v => model.Vertices[v].Name)],
            [.. members.Select(m => m.Project).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. members.GroupBy(m => m.Namespace ?? string.Empty, StringComparer.Ordinal)
                .Select(g => new NamespaceShare(g.Key, g.Count()))
                .OrderByDescending(n => n.Types)
                .ThenBy(n => n.Namespace, StringComparer.Ordinal)],
            [.. vertices.Where(v => !model.IsType(v)).Select(v => model.Vertices[v].Name).Order(StringComparer.Ordinal)],
            shared,
            Links(dependsOn),
            Links(usedBy),
            internalWeights,
            externalWeights,
            members);
    }

    private static List<CandidateLink> Links(Dictionary<string, double> weights) =>
        [.. weights.Select(w => new CandidateLink(w.Key, Round(w.Value)))
            .OrderByDescending(l => l.Weight)
            .ThenBy(l => l.Candidate, StringComparer.Ordinal)];

    private static Confidence Rate(double cohesion, int types) => (cohesion, types) switch
    {
        ( >= 0.75, >= 3) => Confidence.High,
        ( >= 0.5, _) => Confidence.Medium,
        _ => Confidence.Low,
    };

    private static List<NamespaceSplit> NamespaceSplits(ArchitectureGraph graph, Model model, Dictionary<int, string> candidateOf) =>
        [.. Enumerable.Range(0, model.Vertices.Count)
            .Where(model.IsType)
            .GroupBy(v => Namespace(graph, model.Vertices[v]) ?? string.Empty, StringComparer.Ordinal)
            .Select(g => new NamespaceSplit(
                g.Key,
                g.Count(),
                [.. g.Where(candidateOf.ContainsKey)
                    .GroupBy(v => candidateOf[v], StringComparer.Ordinal)
                    .Select(c => new CandidateShare(c.Key, c.Count()))
                    .OrderByDescending(c => c.Types)
                    .ThenBy(c => c.Candidate, StringComparer.Ordinal)]))
            .Where(s => s.Candidates.Count >= 2)
            .OrderBy(s => s.Namespace, StringComparer.Ordinal)];

    private static List<SharedTable> SharedTables(Model model, Dictionary<int, string> candidateOf) =>
        [.. model.TableAccess
            .GroupBy(a => a.Table)
            .Select(g => (Table: g.Key, Candidates: g.Select(a => candidateOf.GetValueOrDefault(a.Type)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()))
            .Where(t => t.Candidates.Count >= 2)
            .Select(t => new SharedTable(model.Vertices[t.Table].Name, candidateOf.GetValueOrDefault(t.Table), t.Candidates))
            .OrderBy(t => t.Table, StringComparer.Ordinal)];

    private static Dictionary<List<int>, string> Name(ArchitectureGraph graph, Model model, List<List<int>> groups)
    {
        var names = new Dictionary<List<int>, string>(ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            names[group] = BaseName(graph, model, group);
        }

        foreach (var clash in groups.GroupBy(g => names[g], StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            foreach (var group in clash.OrderByDescending(g => g.Count(model.IsType)).Skip(1))
            {
                var hub = group.Where(model.IsType).Select(v => model.Vertices[v].Name).Order(StringComparer.Ordinal).FirstOrDefault() ?? "tables";
                names[group] = $"{clash.Key} ({hub})";
            }
        }

        return names;
    }

    private static string BaseName(ArchitectureGraph graph, Model model, List<int> group)
    {
        var namespaces = group.Where(model.IsType).Select(v => Namespace(graph, model.Vertices[v]) ?? string.Empty).ToList();
        if (namespaces.Count == 0)
        {
            return string.Join(", ", group.Select(v => model.Vertices[v].Name).Order(StringComparer.Ordinal));
        }

        var prefixes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var ns in namespaces)
        {
            var parts = ns.Split('.');
            for (var i = 1; i <= parts.Length; i++)
            {
                var prefix = string.Join('.', parts[..i]);
                prefixes[prefix] = prefixes.GetValueOrDefault(prefix) + 1;
            }
        }

        var threshold = Math.Ceiling(namespaces.Count * 0.6);
        var chosen = prefixes
            .Where(p => p.Value >= threshold && p.Key.Length > 0)
            .OrderByDescending(p => p.Key.Count(c => c == '.'))
            .ThenByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key)
            .FirstOrDefault()
            ?? namespaces.GroupBy(n => n, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;

        if (chosen.Contains('.', StringComparison.Ordinal))
        {
            return chosen;
        }

        var second = prefixes
            .Where(p => p.Key.Count(c => c == '.') == 1 && p.Key.StartsWith(chosen + ".", StringComparison.Ordinal))
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Take(2)
            .Select(p => p.Key)
            .ToList();
        return second.Count == 2 ? string.Join(" + ", second) : chosen;
    }

    private static BoundaryMember Member(ArchitectureGraph graph, Node node) =>
        new(node.Id, node.Name, node.Kind, Namespace(graph, node), graph.AncestorOrSelf(node, NodeKind.Project)?.Name);

    private static string? Namespace(ArchitectureGraph graph, Node node) =>
        graph.AncestorOrSelf(node, NodeKind.Namespace)?.Name;

    private static double Round(double value) => Math.Round(value, 4, MidpointRounding.ToEven);

    private sealed record Link(int A, int B, double Weight, Source Source);

    private sealed class Model
    {
        public List<Node> Vertices { get; } = [];

        public List<Link> Links { get; } = [];

        public List<(int Source, int Target, double Weight)> Dependencies { get; } = [];

        public List<(int Type, int Table)> TableAccess { get; } = [];

        public DiscoveryInputs Inputs { get; private set; } = null!;

        public IEnumerable<WeightedEdge> Edges => Links.Select(l => new WeightedEdge(l.A, l.B, l.Weight));

        public bool IsType(int vertex) => Vertices[vertex].Kind != NodeKind.Table;

        public static Model Build(ArchitectureGraph graph, ChangeHistory? history, DiscoveryOptions options)
        {
            var model = new Model();
            var types = graph.Nodes
                .Where(n => Rollup.IsType(n) && IsTopLevel(graph, n) && n.Locations.Count > 0 && !IsTest(graph, n))
                .OrderBy(n => n.Key, StringComparer.Ordinal)
                .ToList();
            var tables = graph.Nodes.Where(n => n.Kind == NodeKind.Table).OrderBy(n => n.Key, StringComparer.Ordinal).ToList();
            model.Vertices.AddRange(types);
            model.Vertices.AddRange(tables);
            var index = model.Vertices.Select((n, i) => (n.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
            var toType = Rollup.ToTopLevelType(graph);

            var codeLinks = 0;
            var code = new SortedDictionary<(int, int), double>();
            foreach (var derived in Rollup.Derive(graph, toType))
            {
                if (index.TryGetValue(derived.Source, out var s) && index.TryGetValue(derived.Target, out var t))
                {
                    var weight = derived.Underlying.Sum(e => e.Weight);
                    model.Dependencies.Add((s, t, weight));
                    var key = s < t ? (s, t) : (t, s);
                    code[key] = code.GetValueOrDefault(key) + weight;
                    codeLinks++;
                }
            }

            foreach (var ((a, b), weight) in code)
            {
                model.Links.Add(new Link(a, b, weight, Source.Code));
            }

            var data = new SortedDictionary<(int, int), double>();
            foreach (var edge in graph.Edges.Where(e => e.Kind is EdgeKind.Reads or EdgeKind.Writes && e.Resolution == Resolution.Resolved))
            {
                if (graph.TryGetNode(edge.Source, out var source) && toType(source) is { } type
                    && index.TryGetValue(type.Id, out var s) && index.TryGetValue(edge.Target, out var t))
                {
                    data[(s, t)] = data.GetValueOrDefault((s, t)) + edge.Weight;
                }
            }

            foreach (var ((type, table), weight) in data)
            {
                model.Links.Add(new Link(type, table, weight, Source.Data));
                model.TableAccess.Add((type, table));
            }

            var historyLinks = 0;
            if (history is not null)
            {
                var byFile = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                for (var v = 0; v < types.Count; v++)
                {
                    foreach (var file in types[v].Locations.Select(l => l.File.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!byFile.TryGetValue(file, out var list))
                        {
                            byFile[file] = list = [];
                        }

                        list.Add(v);
                    }
                }

                var pairs = new SortedDictionary<(int, int), (double Weight, int Commits)>();
                foreach (var commit in history.Commits)
                {
                    var touched = commit.Select(f => byFile.GetValueOrDefault(f)).OfType<List<int>>().SelectMany(l => l).Distinct().Order().ToList();
                    if (touched.Count < 2)
                    {
                        continue;
                    }

                    var share = 1.0 / (touched.Count - 1);
                    for (var i = 0; i < touched.Count; i++)
                    {
                        for (var j = i + 1; j < touched.Count; j++)
                        {
                            var (weight, commits) = pairs.GetValueOrDefault((touched[i], touched[j]));
                            pairs[(touched[i], touched[j])] = (weight + share, commits + 1);
                        }
                    }
                }

                foreach (var ((a, b), (weight, commits)) in pairs)
                {
                    if (commits >= options.MinimumCoChanges)
                    {
                        model.Links.Add(new Link(a, b, weight * options.HistoryWeight, Source.History));
                        historyLinks++;
                    }
                }
            }

            model.Inputs = new DiscoveryInputs(types.Count, tables.Count, codeLinks, data.Count, history is not null, history?.CommitsRead ?? 0, historyLinks);
            return model;
        }

        private static bool IsTopLevel(ArchitectureGraph graph, Node node) =>
            node.ParentId is null || !graph.TryGetNode(node.ParentId, out var parent) || !Rollup.IsType(parent);

        private static bool IsTest(ArchitectureGraph graph, Node node) =>
            graph.AncestorOrSelf(node, NodeKind.Project)?.Attributes.GetValueOrDefault("isTest") is true;
    }
}
