using Seamline.Findings;

namespace Seamline.Runtime;

public sealed record RuntimeInputs(int Traces, int Spans, int Services, int SpansMappedToCode);

public sealed record ObservedService(string Name, string? Project, int Spans, IReadOnlyList<string> Operations);

public sealed record ServiceCall(string From, string To, int Calls, int Errors, double P50Ms, double P99Ms, bool StaticDependency);

public sealed record MethodCall(string Caller, string Callee, int Calls, bool Static);

public sealed record ObservedTableAccess(string Service, string? Project, string Table, string? System, string? Operation, int Calls, bool Static);

public sealed record CallChain(string Entry, IReadOnlyList<string> Services, int Hops, double DurationMs, string TraceId);

public sealed record Calibration(int Samples, double RoundTripP50Ms, double RoundTripP99Ms, IReadOnlyList<string> Assume);

public sealed record RuntimeReport(
    string Schema,
    string SchemaVersion,
    string SnapshotId,
    RuntimeInputs Inputs,
    IReadOnlyList<ObservedService> Services,
    IReadOnlyList<ServiceCall> ServiceCalls,
    int MethodCallsObserved,
    int MethodCallsConfirmed,
    IReadOnlyList<MethodCall> MethodCallsNotInStaticGraph,
    IReadOnlyList<ObservedTableAccess> Tables,
    IReadOnlyList<CallChain> Chains,
    Calibration? Calibration,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<string> Limitations)
{
    public const string Version = "0.1.0";
}
