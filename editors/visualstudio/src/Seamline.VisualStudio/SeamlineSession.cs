using System.Diagnostics;
using System.Globalization;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Documents;
using Microsoft.VisualStudio.Extensibility.Languages;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.ProjectSystem.Query;
using Microsoft.VisualStudio.RpcContracts.DiagnosticManagement;
using Seamline.VisualStudio.Snapshots;
using Range = Microsoft.VisualStudio.RpcContracts.Utilities.Range;

namespace Seamline.VisualStudio;

internal sealed class SeamlineSession(VisualStudioExtensibility extensibility) : IDisposable
{
    private const int RelatedLocationsInMessage = 5;
    private static readonly Uri RulesHelp = new("https://github.com/thesoftwaremasons/seamline#rules");

    private readonly SemaphoreSlim analyzing = new(1, 1);
    private readonly SemaphoreSlim reporting = new(1, 1);
    private readonly HashSet<Uri> reported = [];
    private DiagnosticsReporter? diagnostics;
    private OutputChannel? output;
    private FileSystemWatcher? watcher;
    private Process? dashboard;
    private string? dashboardAddress;

    private static string Command => Environment.GetEnvironmentVariable("SEAMLINE_COMMAND") is { Length: > 0 } command ? command : "seamline";

    public async Task AnalyzeAsync(CancellationToken cancellationToken)
    {
        var solution = await SolutionAsync(cancellationToken);
        if (solution is null)
        {
            await ShowAsync("Open a .NET solution first.", cancellationToken);
            return;
        }

        if (!await analyzing.WaitAsync(0, cancellationToken))
        {
            await ShowAsync("Seamline is already analyzing this solution.", cancellationToken);
            return;
        }

        try
        {
            var channel = await OutputAsync(cancellationToken);
            int exitCode;
            try
            {
                exitCode = await RunAsync(["analyze", solution.Path, "--no-color"], solution.Directory, channel, cancellationToken);
            }
            catch (System.ComponentModel.Win32Exception exception)
            {
                await ShowAsync($"Could not run '{Command}': {exception.Message}. Install it with 'dotnet tool install --global Seamline', or set SEAMLINE_COMMAND to its full path.", cancellationToken);
                return;
            }

            if (exitCode != 0)
            {
                await ShowAsync($"seamline analyze exited with code {exitCode}. The Seamline pane of the Output window has the details.", cancellationToken);
            }

            await ReportAsync(solution.Directory, cancellationToken);
        }
        finally
        {
            analyzing.Release();
        }
    }

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        var solution = await SolutionAsync(cancellationToken);
        if (solution is null)
        {
            await ShowAsync("Open a .NET solution first.", cancellationToken);
            return;
        }

        var summary = await ReportAsync(solution.Directory, cancellationToken);
        if (summary is null)
        {
            await ShowAsync("No Seamline snapshot under this solution yet. Run Tools > Analyze with Seamline first.", cancellationToken);
        }
    }

    public async Task OpenDashboardAsync(CancellationToken cancellationToken)
    {
        if (dashboard is { HasExited: false } && dashboardAddress is not null)
        {
            Browse(dashboardAddress);
            return;
        }

        var solution = await SolutionAsync(cancellationToken);
        var folder = solution is null ? null : SnapshotReader.FindSnapshotFolders(solution.Directory) is [var first, ..] ? first : null;
        if (solution is null || folder is null)
        {
            await ShowAsync("No Seamline snapshot under this solution yet. Run Tools > Analyze with Seamline first.", cancellationToken);
            return;
        }

        var channel = await OutputAsync(cancellationToken);
        var process = Start(["dashboard", folder, "--no-open"], solution.Directory);
        var address = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new System.Text.StringBuilder();
        process.OutputDataReceived += (_, line) =>
        {
            if (line.Data is null)
            {
                address.TrySetResult(null);
                return;
            }

            _ = channel.Writer.WriteLineAsync(line.Data);
            seen.AppendLine(line.Data);
            if (SnapshotReader.ParseDashboardAddress(seen.ToString()) is { } found)
            {
                address.TrySetResult(found);
            }
        };
        process.ErrorDataReceived += (_, line) => _ = line.Data is null ? Task.CompletedTask : channel.Writer.WriteLineAsync(line.Data);

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            process.Dispose();
            await ShowAsync($"Could not run '{Command}': {exception.Message}. Install it with 'dotnet tool install --global Seamline', or set SEAMLINE_COMMAND to its full path.", cancellationToken);
            return;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var started = await address.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ContinueWith(task => task.IsCompletedSuccessfully ? task.Result : null, TaskScheduler.Default);
        if (started is null)
        {
            Stop(process);
            await ShowAsync("The Seamline dashboard did not start. The Seamline pane of the Output window has the details.", cancellationToken);
            return;
        }

        StopDashboard();
        dashboard = process;
        dashboardAddress = started;
        Browse(started);
    }

    public void Dispose()
    {
        StopDashboard();
        watcher?.Dispose();
        diagnostics?.Dispose();
        output?.Dispose();
        analyzing.Dispose();
        reporting.Dispose();
    }

    private async Task<LoadedSnapshot?> ReportAsync(string solutionDirectory, CancellationToken cancellationToken)
    {
        Watch(solutionDirectory);
        await reporting.WaitAsync(cancellationToken);
        try
        {
            diagnostics ??= extensibility.Languages().GetDiagnosticsReporter("Seamline");
            foreach (var uri in reported)
            {
                await diagnostics.ClearDiagnosticsAsync(uri, cancellationToken);
            }

            reported.Clear();
            LoadedSnapshot? last = null;
            var list = new List<DocumentDiagnostic>();
            var documents = new HashSet<Uri>();
            foreach (var folder in SnapshotReader.FindSnapshotFolders(solutionDirectory))
            {
                try
                {
                    last = SnapshotReader.Load(folder);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
                {
                    var channel = await OutputAsync(cancellationToken);
                    await channel.Writer.WriteLineAsync($"Could not read {folder}: {exception.Message}");
                    continue;
                }

                foreach (var problem in last.Problems)
                {
                    var uri = new Uri(problem.Span.File);
                    documents.Add(uri);
                    list.Add(ToDiagnostic(uri, problem, last.Root));
                }
            }

            if (list.Count > 0)
            {
                await diagnostics.ReportDiagnosticsAsync(list, cancellationToken);
                reported.UnionWith(documents);
            }

            if (last is not null)
            {
                var channel = await OutputAsync(cancellationToken);
                await channel.Writer.WriteLineAsync(last.Summary);
            }

            return last;
        }
        finally
        {
            reporting.Release();
        }
    }

    private static DocumentDiagnostic ToDiagnostic(Uri document, Problem problem, string root)
    {
        var message = problem.Describe();
        if (problem.Related.Count > 0)
        {
            var places = problem.Related.Take(RelatedLocationsInMessage)
                .Select(span => string.Create(CultureInfo.InvariantCulture, $"{Path.GetRelativePath(root, span.File)}({span.StartLine})"));
            var more = problem.Related.Count > RelatedLocationsInMessage ? $" and {problem.Related.Count - RelatedLocationsInMessage} more" : "";
            message = $"{message} Also at {string.Join(", ", places)}{more}.";
        }

        return new DocumentDiagnostic(document, ToRange(problem.Span), message)
        {
            ErrorCode = problem.RuleId,
            ProviderName = "Seamline",
            HelpLink = RulesHelp.ToString(),
            Severity = problem.Severity switch
            {
                "critical" => DiagnosticSeverity.Error,
                "major" => DiagnosticSeverity.Warning,
                "minor" => DiagnosticSeverity.Information,
                _ => DiagnosticSeverity.Hint,
            },
        };
    }

    private static Range ToRange(Span span) => new(
        Math.Max(0, span.StartLine - 1),
        Math.Max(0, span.StartColumn - 1),
        Math.Max(0, span.EndLine - 1),
        Math.Max(0, span.EndColumn - 1));

    private void Watch(string solutionDirectory)
    {
        if (watcher?.Path == solutionDirectory)
        {
            return;
        }

        watcher?.Dispose();
        watcher = new FileSystemWatcher(solutionDirectory, "latest.json")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        FileSystemEventHandler changed = (_, change) =>
        {
            if (Path.GetFileName(Path.GetDirectoryName(change.FullPath)) == ".seamline" && analyzing.CurrentCount > 0)
            {
                _ = ReportQuietlyAsync(solutionDirectory);
            }
        };
        watcher.Changed += changed;
        watcher.Created += changed;
        watcher.EnableRaisingEvents = true;
    }

    private async Task ReportQuietlyAsync(string solutionDirectory)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await ReportAsync(solutionDirectory, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private async Task<OpenSolution?> SolutionAsync(CancellationToken cancellationToken)
    {
        var solutions = await extensibility.Workspaces().QuerySolutionAsync(solution => solution.With(s => s.Path).With(s => s.Directory), cancellationToken);
        var solution = solutions.FirstOrDefault();
        return solution is { Path.Length: > 0, Directory.Length: > 0 } ? new OpenSolution(solution.Path, solution.Directory) : null;
    }

    private async Task<OutputChannel> OutputAsync(CancellationToken cancellationToken) =>
        output ??= await extensibility.Views().Output.CreateOutputChannelAsync("Seamline", cancellationToken);

    private async Task ShowAsync(string message, CancellationToken cancellationToken) =>
        await extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);

    private static async Task<int> RunAsync(IReadOnlyList<string> arguments, string workingDirectory, OutputChannel channel, CancellationToken cancellationToken)
    {
        using var process = Start(arguments, workingDirectory);
        process.OutputDataReceived += (_, line) => _ = line.Data is null ? Task.CompletedTask : channel.Writer.WriteLineAsync(line.Data);
        process.ErrorDataReceived += (_, line) => _ = line.Data is null ? Task.CompletedTask : channel.Writer.WriteLineAsync(line.Data);
        await channel.Writer.WriteLineAsync($"> {Command} {string.Join(' ', arguments.Select(Quote))}");
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            throw;
        }

        return process.ExitCode;
    }

    private static Process Start(IReadOnlyList<string> arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(Command)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["NO_COLOR"] = "1";
        return new Process { StartInfo = info, EnableRaisingEvents = true };
    }

    private static string Quote(string argument) => argument.Contains(' ', StringComparison.Ordinal) ? $"\"{argument}\"" : argument;

    private static void Browse(string address) => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();

    private void StopDashboard()
    {
        if (dashboard is not null)
        {
            Stop(dashboard);
            dashboard = null;
            dashboardAddress = null;
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }

        process.Dispose();
    }

    private sealed record OpenSolution(string Path, string Directory);
}
