namespace Seamline.Graph.Model;

public sealed class ArchitectureGraph
{
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Node> _nodesByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Edge> _edges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Evidence> _evidence = new(StringComparer.Ordinal);

    public IReadOnlyCollection<Node> Nodes => _nodes.Values;
    public IReadOnlyCollection<Edge> Edges => _edges.Values;
    public IReadOnlyCollection<Evidence> Evidence => _evidence.Values;

    public Node GetNode(string id) => _nodes[id];

    public bool TryGetNode(string id, out Node node) => _nodes.TryGetValue(id, out node!);

    public Node? FindByKey(NodeKind kind, string key) =>
        _nodesByKey.TryGetValue(CompositeKey(kind, key), out var node) ? node : null;

    public Edge? FindEdge(string id) => _edges.GetValueOrDefault(id);

    public Evidence? FindEvidence(string id) => _evidence.GetValueOrDefault(id);

    public Node AddNode(NodeKind kind, string key, string name, string? parentId = null, string? subkind = null, string? language = null)
    {
        var composite = CompositeKey(kind, key);
        if (_nodesByKey.TryGetValue(composite, out var existing))
        {
            return existing;
        }

        var id = StableId.ForNode(kind, key);
        if (_nodes.TryGetValue(id, out var clash))
        {
            throw new IdCollisionException(id, clash.Key, key);
        }

        var node = new Node { Id = id, Kind = kind, Key = key, Name = name, ParentId = parentId, Subkind = subkind, Language = language };
        _nodes.Add(id, node);
        _nodesByKey.Add(composite, node);
        return node;
    }

    public Edge AddOccurrence(
        string source,
        EdgeKind kind,
        string target,
        Evidence evidence,
        CallContext? context = null,
        IReadOnlyDictionary<string, object>? attributes = null,
        Confidence cap = Confidence.Certain)
    {
        var id = StableId.ForEdge(source, kind, target);
        if (!_edges.TryGetValue(id, out var edge))
        {
            edge = new Edge { Id = id, Kind = kind, Source = source, Target = target, Confidence = Confidence.Unknown };
            _edges.Add(id, edge);
        }

        if (attributes is not null)
        {
            foreach (var (name, value) in attributes)
            {
                edge.Attributes.TryAdd(name, value);
            }
        }

        _evidence.TryAdd(evidence.Id, evidence);
        if (edge.Occurrences.TrueForAll(o => o.Evidence != evidence.Id))
        {
            edge.Occurrences.Add(new Occurrence(evidence.Location, evidence.Id, context is { IsEmpty: false } ? context : null));
        }

        var confidence = Min(Model.Evidence.DefaultConfidence(evidence.Category), cap);
        if (confidence > edge.Confidence)
        {
            edge.Confidence = confidence;
        }

        return edge;
    }

    public void AddEvidence(Evidence evidence) => _evidence.TryAdd(evidence.Id, evidence);

    public static ArchitectureGraph Restore(IEnumerable<Node> nodes, IEnumerable<Edge> edges, IEnumerable<Evidence> evidence)
    {
        var graph = new ArchitectureGraph();
        foreach (var node in nodes)
        {
            graph._nodes.Add(node.Id, node);
            graph._nodesByKey.TryAdd(CompositeKey(node.Kind, node.Key), node);
        }

        foreach (var edge in edges)
        {
            graph._edges.Add(edge.Id, edge);
        }

        foreach (var item in evidence)
        {
            graph._evidence.TryAdd(item.Id, item);
        }

        return graph;
    }

    public IEnumerable<Node> Ancestors(Node node)
    {
        var current = node;
        while (current.ParentId is not null && _nodes.TryGetValue(current.ParentId, out var parent))
        {
            yield return parent;
            current = parent;
        }
    }

    public Node? AncestorOrSelf(Node node, NodeKind kind) =>
        node.Kind == kind ? node : Ancestors(node).FirstOrDefault(a => a.Kind == kind);

    private static Confidence Min(Confidence a, Confidence b) => a < b ? a : b;

    private static string CompositeKey(NodeKind kind, string key) => $"{(int)kind}\n{key}";
}

public sealed class IdCollisionException(string id, string firstKey, string secondKey)
    : Exception($"Identifier collision on {id}: '{firstKey}' and '{secondKey}'.");
