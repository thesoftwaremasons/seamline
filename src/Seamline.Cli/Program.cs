using System.CommandLine;
using Seamline.Cli;
using Seamline.Mcp;

var path = new Argument<string>("path")
{
    Description = "A .sln, .slnx or .csproj file, or a folder that contains exactly one.",
    DefaultValueFactory = _ => ".",
};
var trust = new Option<bool>("--trust")
{
    Description = "Evaluate MSBuild for full semantic analysis. This runs build logic from the repository, so only use it on code you would build.",
};
var fetchPackages = new Option<bool>("--fetch-packages")
{
    Description = "In safe mode, download missing NuGet packages from nuget.org and reference their assemblies as metadata. No package or repository code runs.",
};
var output = new Option<string?>("--out") { Description = "Folder for snapshots. Defaults to .seamline next to the input." };
var extract = new Option<string[]>("--extract")
{
    Description = "A project or namespace to assess as a future service. Reports calls that would become network N+1s, transactions that would split, and shared tables. Repeatable.",
};
var assume = new Option<string[]>("--assume")
{
    Description = "Override a distributed-systems assumption used by --extract, as key=value. Keys: rtt (ms, default 2), rtt-p99 (ms, 25), loop-iterations (10), availability (99.95%), call-failure-rate (0.01%), latency-budget (ms, 100), availability-target (99.9%). Repeatable.",
};
var traces = new Option<string[]>("--traces")
{
    Description = "OpenTelemetry traces exported as OTLP JSON (a file or JSON lines). Observed calls, service hops and table access are checked against the static graph and written to runtime.json. Repeatable.",
};
var serviceMap = new Option<string[]>("--service-map")
{
    Description = "Map an OpenTelemetry service.name to a project, as service=Project, when the names differ. Repeatable.",
};
var noColor = new Option<bool>("--no-color") { Description = "Plain text output without colors or styling. Also honoured through the NO_COLOR environment variable." };
var format = new Option<string>("--format") { Description = "Console output format.", DefaultValueFactory = _ => "text" };
format.AcceptOnlyFromAmong("text", "json");

var analyze = new Command("analyze", "Analyze a .NET solution and write a snapshot with the graph, findings and coverage.")
{
    path,
    trust,
    fetchPackages,
    output,
    extract,
    assume,
    traces,
    serviceMap,
    format,
    noColor,
};
analyze.SetAction((result, cancellationToken) => AnalyzeCommand.RunAsync(
    result.GetValue(path)!,
    result.GetValue(trust),
    result.GetValue(fetchPackages),
    result.GetValue(output),
    result.GetValue(extract) ?? [],
    result.GetValue(assume) ?? [],
    result.GetValue(traces) ?? [],
    result.GetValue(serviceMap) ?? [],
    result.GetValue(format) == "json",
    result.GetValue(noColor) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")),
    cancellationToken));

var snapshots = new Argument<string>("path")
{
    Description = "A folder that holds a .seamline snapshot folder, or the snapshot folder itself.",
    DefaultValueFactory = _ => ".",
};
var mcp = new Command("mcp", "Serve saved snapshots to AI agents over the Model Context Protocol (stdio). Read-only: it never analyzes, builds or changes code.")
{
    snapshots,
};
mcp.SetAction(async (result, cancellationToken) =>
{
    await SeamlineServer.RunStdioAsync(new SnapshotStore(SnapshotStore.Locate(result.GetValue(snapshots)!)), cancellationToken).ConfigureAwait(false);
    return ExitCodes.Success;
});

var dashboardPath = new Argument<string>("path")
{
    Description = "A folder that holds a .seamline snapshot folder, or the .seamline folder itself.",
    DefaultValueFactory = _ => ".",
};
var snapshotId = new Option<string?>("--snapshot") { Description = "The snapshot id to show. Defaults to the latest." };
var port = new Option<int>("--port") { Description = "Local port for the dashboard. The next free port is used if it is taken.", DefaultValueFactory = _ => 5178 };
var noOpen = new Option<bool>("--no-open") { Description = "Do not open a browser." };
var export = new Option<string?>("--export") { Description = "Write a static copy of the dashboard with the snapshot to this folder instead of serving it, for hosting or sharing." };
var dashboard = new Command("dashboard", "Open a snapshot in the dashboard, served on localhost. Read-only.")
{
    dashboardPath,
    snapshotId,
    port,
    noOpen,
    export,
};
dashboard.SetAction((result, cancellationToken) => DashboardCommand.RunAsync(
    result.GetValue(dashboardPath)!,
    result.GetValue(snapshotId),
    result.GetValue(port),
    !result.GetValue(noOpen),
    result.GetValue(export),
    cancellationToken));

var checkPath = new Argument<string>("path")
{
    Description = "A folder that holds a .seamline snapshot folder, or the .seamline folder itself.",
    DefaultValueFactory = _ => ".",
};
var checkSnapshot = new Option<string?>("--snapshot") { Description = "The snapshot id to check. Defaults to the latest." };
var failOn = new Option<string>("--fail-on") { Description = "Lowest severity that fails the check.", DefaultValueFactory = _ => "major" };
failOn.AcceptOnlyFromAmong("info", "minor", "major", "critical");
var baseline = new Option<string?>("--baseline") { Description = "A findings.json, or a snapshot folder, whose findings are accepted. Only new findings fail the check." };
var checkFormat = new Option<string>("--format") { Description = "Console output format.", DefaultValueFactory = _ => "text" };
checkFormat.AcceptOnlyFromAmong("text", "json");
var checkNoColor = new Option<bool>("--no-color") { Description = "Plain text output without colors or styling." };
var check = new Command("check", "Fail (exit code 1) when the latest snapshot has new findings at or above a severity. For CI; run seamline analyze first.")
{
    checkPath,
    checkSnapshot,
    failOn,
    baseline,
    checkFormat,
    checkNoColor,
};
check.SetAction((result, _) => CheckCommand.RunAsync(
    result.GetValue(checkPath)!,
    result.GetValue(checkSnapshot),
    result.GetValue(failOn)!,
    result.GetValue(baseline),
    result.GetValue(checkFormat) == "json",
    result.GetValue(checkNoColor) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))));

var runtimePath = new Argument<string>("path")
{
    Description = "A folder that holds a .seamline snapshot folder, or the .seamline folder itself.",
    DefaultValueFactory = _ => ".",
};
var runtimeSnapshot = new Option<string?>("--snapshot") { Description = "The snapshot to compare the traces with. Defaults to the latest." };
var runtimeTraces = new Option<string[]>("--traces")
{
    Description = "OpenTelemetry traces exported as OTLP JSON (a file or JSON lines). Repeatable.",
    Required = true,
};
var runtimeServiceMap = new Option<string[]>("--service-map") { Description = "Map an OpenTelemetry service.name to a project, as service=Project. Repeatable." };
var runtimeFormat = new Option<string>("--format") { Description = "Console output format.", DefaultValueFactory = _ => "text" };
runtimeFormat.AcceptOnlyFromAmong("text", "json");
var runtimeNoColor = new Option<bool>("--no-color") { Description = "Plain text output without colors or styling." };
var runtimeCommand = new Command("runtime", "Compare OpenTelemetry traces with a saved snapshot: calls the static graph missed, hidden service dependencies, tables, long synchronous chains and measured round trips. Read-only.")
{
    runtimePath,
    runtimeSnapshot,
    runtimeTraces,
    runtimeServiceMap,
    runtimeFormat,
    runtimeNoColor,
};
runtimeCommand.SetAction((result, _) => RuntimeCommand.RunAsync(
    result.GetValue(runtimePath)!,
    result.GetValue(runtimeSnapshot),
    result.GetValue(runtimeTraces) ?? [],
    result.GetValue(runtimeServiceMap) ?? [],
    result.GetValue(runtimeFormat) == "json",
    result.GetValue(runtimeNoColor) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))));

var root = new RootCommand("Seamline: evidence-backed architecture analysis for .NET.") { analyze, check, runtimeCommand, dashboard, mcp };
return await root.Parse(args).InvokeAsync().ConfigureAwait(false);
