using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.Drift;

public sealed record SnapshotSide(string SnapshotId, string? Input, DateTimeOffset? CreatedAt, Coverage Coverage)
{
    public double ResolvedRatio => Coverage.References.ResolvedRatio;
}

public sealed record ElementChange(NodeKind Kind, string Name, string? Project);

public sealed record DependencyChange(string Level, string Source, string Target, int Weight);

public sealed record TableAccessChange(string Project, string Table, string Access);

public sealed record FindingChange(string Id, string RuleId, Severity Severity, string Message);

public sealed record MetricChange(string Project, int AfferentBefore, int AfferentAfter, int EfferentBefore, int EfferentAfter, double InstabilityBefore, double InstabilityAfter);

public sealed record DriftSummary(
    int ElementsAdded,
    int ElementsRemoved,
    int ProjectDependenciesAdded,
    int ProjectDependenciesRemoved,
    int NamespaceDependenciesAdded,
    int NamespaceDependenciesRemoved,
    int CyclesAdded,
    int CyclesResolved,
    int FindingsAdded,
    int FindingsResolved,
    int TableAccessAdded,
    double ResolvedRatioChange)
{
    public bool HasStructuralDrift =>
        ProjectDependenciesAdded + NamespaceDependenciesAdded + CyclesAdded + FindingsAdded + TableAccessAdded > 0;
}

public sealed record DriftReport(
    string Schema,
    string SchemaVersion,
    SnapshotSide Base,
    SnapshotSide Head,
    DriftSummary Summary,
    IReadOnlyList<ElementChange> AddedElements,
    IReadOnlyList<ElementChange> RemovedElements,
    IReadOnlyList<DependencyChange> AddedDependencies,
    IReadOnlyList<DependencyChange> RemovedDependencies,
    IReadOnlyList<TableAccessChange> AddedTableAccess,
    IReadOnlyList<TableAccessChange> RemovedTableAccess,
    IReadOnlyList<FindingChange> NewFindings,
    IReadOnlyList<FindingChange> ResolvedFindings,
    IReadOnlyList<MetricChange> MetricChanges,
    IReadOnlyList<string> Notes)
{
    public const string Version = "0.1.0";
}
