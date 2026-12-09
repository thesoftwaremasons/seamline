namespace Seamline.Graph.Serialization;

public sealed record SnapshotManifest(string SnapshotId, string Input, string Mode, DateTimeOffset CreatedAt, string Status, IReadOnlyList<string> Files);
