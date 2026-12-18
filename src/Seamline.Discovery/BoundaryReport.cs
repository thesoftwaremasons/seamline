using Seamline.Graph.Model;

namespace Seamline.Discovery;

public sealed record BoundaryMember(string Id, string Name, NodeKind Kind, string? Namespace, string? Project);

public sealed record NamespaceShare(string Namespace, int Types);

public sealed record CandidateLink(string Candidate, double Weight);

public sealed record LinkWeights(double Code, double Data, double History)
{
    public double Total => Code + Data + History;
}

public sealed record CandidateBoundary(
    string Id,
    string Name,
    Confidence Confidence,
    double Cohesion,
    int Types,
    IReadOnlyList<string> Core,
    IReadOnlyList<string> Projects,
    IReadOnlyList<NamespaceShare> Namespaces,
    IReadOnlyList<string> Tables,
    IReadOnlyList<string> SharedTables,
    IReadOnlyList<CandidateLink> DependsOn,
    IReadOnlyList<CandidateLink> UsedBy,
    LinkWeights Internal,
    LinkWeights External,
    IReadOnlyList<BoundaryMember> Members);

public sealed record CandidateShare(string Candidate, int Types);

public sealed record NamespaceSplit(string Namespace, int Types, IReadOnlyList<CandidateShare> Candidates);

public sealed record SharedTable(string Table, string? Owner, IReadOnlyList<string> Candidates);

public sealed record AlternativeCandidate(string Name, int Types);

public sealed record AlternativePartition(string Label, double Resolution, double Modularity, IReadOnlyList<AlternativeCandidate> Candidates);

public sealed record DiscoveryInputs(int Types, int Tables, int CodeLinks, int DataLinks, bool HistoryUsed, int HistoryCommits, int HistoryLinks);

public sealed record BoundaryReport(
    string Schema,
    string SchemaVersion,
    string SnapshotId,
    double Resolution,
    double Modularity,
    DiscoveryInputs Inputs,
    IReadOnlyList<CandidateBoundary> Candidates,
    IReadOnlyList<BoundaryMember> Unclustered,
    IReadOnlyList<NamespaceSplit> NamespaceSplits,
    IReadOnlyList<SharedTable> SharedTables,
    IReadOnlyList<AlternativePartition> Alternatives,
    string Caveat)
{
    public const string Version = "0.1.0";

    public const string CaveatText =
        "Candidates are clusters of code that depend on each other, share tables and change together. They are technical boundaries to discuss, not validated bounded contexts: confirm them with people who know the domain.";
}
