using System.Text.Json.Serialization;

namespace Seamline.Graph.Model;

public sealed record CallContext(int LoopDepth, IReadOnlyList<string> LoopKinds, string? TransactionScope)
{
    public static readonly CallContext None = new(0, [], null);

    [JsonIgnore]
    public bool IsEmpty => LoopDepth == 0 && TransactionScope is null;
}

public sealed record Occurrence(SourceLocation? Location, string Evidence, CallContext? Context = null);

public sealed class Edge
{
    public required string Id { get; init; }
    public required EdgeKind Kind { get; init; }
    public required string Source { get; init; }
    public required string Target { get; init; }
    public Resolution Resolution { get; set; } = Resolution.Resolved;
    public UnresolvedReason? UnresolvedReason { get; set; }
    public Confidence Confidence { get; set; } = Confidence.Certain;
    public int Weight => Math.Max(1, Occurrences.Count);
    public SortedDictionary<string, object> Attributes { get; init; } = new(StringComparer.Ordinal);
    public List<Occurrence> Occurrences { get; init; } = [];
}
