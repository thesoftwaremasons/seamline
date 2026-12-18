using Seamline.Distributed;
using Seamline.Findings;

namespace Seamline.Migration;

public sealed record BoundaryCall(string Caller, string Callee, int Sites, bool InLoop, bool InTransaction);

public sealed record TableUsage(string Table, IReadOnlyList<string> ModuleReaders, IReadOnlyList<string> ModuleWriters, IReadOnlyList<string> OutsideReaders, IReadOnlyList<string> OutsideWriters)
{
    public string Ownership => (ModuleReaders.Count + ModuleWriters.Count > 0, OutsideReaders.Count + OutsideWriters.Count > 0) switch
    {
        (true, true) => "shared",
        (true, false) => "moves_with_module",
        _ => "stays",
    };
}

public sealed record ExtractionSummary(
    int ModuleTypes,
    int ModuleMethods,
    int InboundCallEdges,
    int OutboundCallEdges,
    int CallsInLoops,
    int SplitTransactions,
    int SharedTables,
    int ContractTypes,
    int AffectedEntryPoints,
    double BlastRadius,
    double WorstAddedLatencyMs,
    double WorstAvailability);

public sealed record ExtractionReport(
    string Schema,
    string SchemaVersion,
    string SnapshotId,
    string Module,
    string MatchedBy,
    ExtractionSummary Summary,
    IReadOnlyList<BoundaryCall> Inbound,
    IReadOnlyList<BoundaryCall> Outbound,
    IReadOnlyList<TableUsage> Tables,
    IReadOnlyList<string> ContractTypes,
    IReadOnlyList<Finding> Findings,
    DistributedImpact Distributed)
{
    public const string Version = "0.3.0";

    public MigrationPlan? Plan { get; init; }
}
