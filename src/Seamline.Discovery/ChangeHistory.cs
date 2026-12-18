using System.Diagnostics;

namespace Seamline.Discovery;

public sealed record ChangeHistory(int CommitsRead, IReadOnlyList<IReadOnlyList<string>> Commits)
{
    public const int MaxCommits = 2000;
    public const int MaxFilesPerCommit = 40;

    public static readonly ChangeHistory Empty = new(0, []);

    public static ChangeHistory Parse(string gitLog, int maxFilesPerCommit = MaxFilesPerCommit)
    {
        var commits = new List<IReadOnlyList<string>>();
        var read = 0;
        foreach (var block in gitLog.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
        {
            if (block.Trim().Length == 0)
            {
                continue;
            }

            var files = block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(f => f.Replace('\\', '/'))
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();

            read++;
            if (files.Count >= 2 && files.Count <= maxFilesPerCommit)
            {
                commits.Add(files);
            }
        }

        return new ChangeHistory(read, commits);
    }

    public static async Task<ChangeHistory> ReadAsync(string directory, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
        {
            "-c", "core.fsmonitor=false", "--no-pager",
            "log", "--no-merges", "--no-renames", "--relative", "--name-only", "--format=%x1e",
            $"--max-count={MaxCommits}", "--", ".",
        })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start git.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var log = await output.ConfigureAwait(false);
        var message = await error.ConfigureAwait(false);
        return process.ExitCode == 0
            ? Parse(log)
            : throw new InvalidOperationException($"git log failed in {directory}: {message.Trim()}");
    }
}
