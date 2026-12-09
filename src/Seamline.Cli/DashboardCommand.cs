using System.Diagnostics;
using Seamline.Mcp;

namespace Seamline.Cli;

internal static class DashboardCommand
{
    public static async Task<int> RunAsync(string path, string? snapshotId, int port, bool open, string? export, CancellationToken cancellationToken)
    {
        string directory;
        string id;
        try
        {
            var snapshot = new SnapshotStore(SnapshotStore.Locate(path)).Load(snapshotId);
            directory = snapshot.Directory;
            id = snapshot.Manifest.SnapshotId;
        }
        catch (Exception ex) when (ex is SnapshotNotFoundException or IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        var assets = DashboardServer.FindAssets();
        if (assets is null)
        {
            await Console.Error.WriteLineAsync("The dashboard has not been built. Run 'npm ci' and 'npm run build' in the dashboard folder, then try again.").ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        if (export is not null)
        {
            DashboardServer.Export(directory, assets, export);
            Console.WriteLine($"Wrote a static dashboard for snapshot {id} to {Path.GetFullPath(export)}");
            return ExitCodes.Success;
        }

        using var server = new DashboardServer(directory, assets);
        try
        {
            server.Start(port);
        }
        catch (System.Net.HttpListenerException ex)
        {
            await Console.Error.WriteLineAsync($"Could not listen on ports {port} to {port + 19}: {ex.Message}. Pick another with --port.").ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        Console.WriteLine($"Serving snapshot {id} from {directory}");
        Console.WriteLine($"Dashboard: {server.Address}");
        Console.WriteLine("Press Ctrl+C to stop.");
        if (open)
        {
            OpenBrowser(server.Address!);
        }

        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        return ExitCodes.Success;
    }

    private static void OpenBrowser(Uri address)
    {
        try
        {
            var start = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(address.ToString()) { UseShellExecute = true }
                : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", address.ToString()) { UseShellExecute = false };
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine("Open the address above in your browser.");
        }
    }
}
