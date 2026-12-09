namespace Seamline.Graph.Model;

public sealed class Node
{
    public required string Id { get; init; }
    public required NodeKind Kind { get; init; }
    public string? Subkind { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? ParentId { get; init; }
    public string? Language { get; init; }
    public List<SourceLocation> Locations { get; init; } = [];
    public SortedDictionary<string, object> Attributes { get; init; } = new(StringComparer.Ordinal);
    public SortedSet<string> Evidence { get; init; } = new(StringComparer.Ordinal);
}
