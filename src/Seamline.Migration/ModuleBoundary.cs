using Seamline.Graph.Model;

namespace Seamline.Migration;

public sealed class ModuleBoundary
{
    private readonly ArchitectureGraph _graph;
    private readonly Dictionary<string, bool> _membership = new(StringComparer.Ordinal);

    private ModuleBoundary(ArchitectureGraph graph, string name, string matchedBy)
    {
        _graph = graph;
        Name = name;
        MatchedBy = matchedBy;
    }

    public string Name { get; }

    public string MatchedBy { get; }

    public static ModuleBoundary? Resolve(ArchitectureGraph graph, string selector)
    {
        if (graph.Nodes.Any(n => n.Kind == NodeKind.Project && string.Equals(n.Name, selector, StringComparison.OrdinalIgnoreCase)))
        {
            return new ModuleBoundary(graph, selector, "project");
        }

        return graph.Nodes.Any(n => n.Kind == NodeKind.Namespace && IsNamespaceMatch(n.Name, selector))
            ? new ModuleBoundary(graph, selector, "namespace")
            : null;
    }

    public IReadOnlyList<Node> Projects() =>
        [.. _graph.Nodes
            .Where(n => n.Kind is NodeKind.Class or NodeKind.Interface && Contains(n.Id))
            .Select(n => _graph.AncestorOrSelf(n, NodeKind.Project))
            .OfType<Node>()
            .DistinctBy(p => p.Id)
            .OrderBy(p => p.Name, StringComparer.Ordinal)];

    public bool Contains(string nodeId)
    {
        if (_membership.TryGetValue(nodeId, out var inside))
        {
            return inside;
        }

        inside = _graph.TryGetNode(nodeId, out var node) && Contains(node);
        _membership[nodeId] = inside;
        return inside;
    }

    public bool IsCode(string nodeId) =>
        _graph.TryGetNode(nodeId, out var node)
        && node.Kind is NodeKind.Method or NodeKind.Class or NodeKind.Interface
        && !IsTest(nodeId);

    public bool IsTest(string nodeId) =>
        _graph.TryGetNode(nodeId, out var node)
        && _graph.AncestorOrSelf(node, NodeKind.Project)?.Attributes.GetValueOrDefault("isTest") is true;

    private bool Contains(Node node)
    {
        var level = MatchedBy == "project" ? NodeKind.Project : NodeKind.Namespace;
        var ancestor = _graph.AncestorOrSelf(node, level);
        return ancestor is not null && (level == NodeKind.Project
            ? string.Equals(ancestor.Name, Name, StringComparison.OrdinalIgnoreCase)
            : IsNamespaceMatch(ancestor.Name, Name));
    }

    private static bool IsNamespaceMatch(string ns, string selector) =>
        string.Equals(ns, selector, StringComparison.Ordinal) || ns.StartsWith(selector + ".", StringComparison.Ordinal);
}
