using System.CommandLine;
using Seamline.Cli;

var path = new Argument<string>("path")
{
    Description = "A .sln, .slnx or .csproj file, or a folder that contains exactly one.",
    DefaultValueFactory = _ => ".",
};
var trust = new Option<bool>("--trust")
{
    Description = "Evaluate MSBuild for full semantic analysis. This runs build logic from the repository, so only use it on code you would build.",
};
var output = new Option<string?>("--out") { Description = "Folder for snapshots. Defaults to .seamline next to the input." };
var format = new Option<string>("--format") { Description = "Console output format.", DefaultValueFactory = _ => "text" };
format.AcceptOnlyFromAmong("text", "json");

var analyze = new Command("analyze", "Analyze a .NET solution and write a snapshot with the graph, findings and coverage.")
{
    path,
    trust,
    output,
    format,
};
analyze.SetAction((result, cancellationToken) => AnalyzeCommand.RunAsync(
    result.GetValue(path)!,
    result.GetValue(trust),
    result.GetValue(output),
    result.GetValue(format) == "json",
    cancellationToken));

var root = new RootCommand("Seamline: evidence-backed architecture analysis for .NET.") { analyze };
return await root.Parse(args).InvokeAsync().ConfigureAwait(false);
