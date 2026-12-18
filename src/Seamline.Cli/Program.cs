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
var history = new Option<bool>("--history")
{
    Description = "Read git history (git log, read-only) and treat files that change together as evidence when discovering candidate boundaries.",
};
var resolution = new Option<double>("--resolution")
{
    Description = "Granularity of candidate boundaries. Lower values give fewer, larger candidates; higher values give more, smaller ones.",
    DefaultValueFactory = _ => 1.0,
};
resolution.Validators.Add(r =>
{
    if (r.GetValueOrDefault<double>() is <= 0 or > 10)
    {
        r.AddError("--resolution must be greater than 0 and at most 10.");
    }
});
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
    history,
    resolution,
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
    result.GetValue(history),
    result.GetValue(resolution),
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

var diffPath = new Argument<string>("path")
{
    Description = "A folder that holds a .seamline snapshot folder, or the .seamline folder itself.",
    DefaultValueFactory = _ => ".",
};
var diffBase = new Option<string?>("--base") { Description = "Snapshot to compare from: an id, a snapshot folder, or a folder with a .seamline folder (its latest snapshot). Defaults to the snapshot before head." };
var diffHead = new Option<string?>("--head") { Description = "Snapshot to compare to, in the same forms as --base. Defaults to the latest." };
var diffFormat = new Option<string>("--format") { Description = "Output format. markdown suits a pull request comment.", DefaultValueFactory = _ => "text" };
diffFormat.AcceptOnlyFromAmong("text", "json", "markdown");
var failOnDrift = new Option<bool>("--fail-on-drift") { Description = "Exit with code 1 when head adds project or namespace dependencies, table access, cycles or findings." };
var diffNoColor = new Option<bool>("--no-color") { Description = "Plain text output without colors or styling." };
var diff = new Command("diff", "Show how the architecture changed between two snapshots: dependencies, table access, cycles, findings and coupling. Read-only.")
{
    diffPath,
    diffBase,
    diffHead,
    diffFormat,
    failOnDrift,
    diffNoColor,
};
diff.SetAction((result, _) => DiffCommand.RunAsync(
    result.GetValue(diffPath)!,
    result.GetValue(diffBase),
    result.GetValue(diffHead),
    result.GetValue(diffFormat)!,
    result.GetValue(failOnDrift),
    result.GetValue(diffNoColor) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))));

var historyPath = new Argument<string>("path")
{
    Description = "A folder that holds a .seamline snapshot folder, or the .seamline folder itself.",
    DefaultValueFactory = _ => ".",
};
var historyFormat = new Option<string>("--format") { Description = "Output format.", DefaultValueFactory = _ => "text" };
historyFormat.AcceptOnlyFromAmong("text", "json");
var historyNoColor = new Option<bool>("--no-color") { Description = "Plain text output without colors or styling." };
var history = new Command("history", "List every saved snapshot, oldest first, with its size, resolved references, cycles and findings, to see the architecture's trend.")
{
    historyPath,
    historyFormat,
    historyNoColor,
};
history.SetAction(result => DiffCommand.History(
    result.GetValue(historyPath)!,
    result.GetValue(historyFormat) == "json",
    result.GetValue(historyNoColor) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))));

var root = new RootCommand("Seamline: evidence-backed architecture analysis for .NET.") { analyze, check, diff, history, dashboard, mcp };
return await root.Parse(args).InvokeAsync().ConfigureAwait(false);
