using System.Net;
using System.Text;
using System.Text.Json;

namespace Seamline.Cli;

internal sealed class DashboardServer : IDisposable
{
    private const string SnapshotPrefix = "/snapshot/";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".ico"] = "image/x-icon",
        [".woff2"] = "font/woff2",
    };

    private readonly string _snapshotDirectory;
    private readonly string _assetsDirectory;
    private HttpListener _listener = new();
    private Task? _loop;

    public DashboardServer(string snapshotDirectory, string assetsDirectory)
    {
        _snapshotDirectory = Path.GetFullPath(snapshotDirectory);
        _assetsDirectory = Path.GetFullPath(assetsDirectory);
    }

    public Uri? Address { get; private set; }

    public static string? FindAssets()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "dashboard");
        if (File.Exists(Path.Combine(bundled, "index.html")))
        {
            return bundled;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var built = Path.Combine(directory.FullName, "dashboard", "dist");
            if (File.Exists(Path.Combine(built, "index.html")))
            {
                return built;
            }
        }

        return null;
    }

    public void Start(int port, int attempts = 20)
    {
        for (var candidate = port; candidate < port + attempts; candidate++)
        {
            var prefix = $"http://localhost:{candidate}/";
            _listener.Close();
            _listener = new HttpListener();
            _listener.Prefixes.Add(prefix);
            try
            {
                _listener.Start();
                Address = new Uri(prefix);
                _loop = Task.Run(AcceptAsync);
                return;
            }
            catch (HttpListenerException) when (candidate < port + attempts - 1)
            {
            }
        }
    }

    public void Dispose()
    {
        if (_listener.IsListening)
        {
            _listener.Stop();
        }

        _listener.Close();
        _loop?.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task AcceptAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => RespondAsync(context));
        }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            if (context.Request.HttpMethod is not ("GET" or "HEAD"))
            {
                response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                return;
            }

            var path = Uri.UnescapeDataString(context.Request.Url?.AbsolutePath ?? "/");
            var (content, type) = Resolve(path);
            if (content is null)
            {
                response.StatusCode = (int)HttpStatusCode.NotFound;
                return;
            }

            response.ContentType = type;
            response.Headers["Cache-Control"] = "no-store";
            response.ContentLength64 = content.Length;
            if (context.Request.HttpMethod == "GET")
            {
                await response.OutputStream.WriteAsync(content).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
            }
        }
    }

    private (byte[]? Content, string Type) Resolve(string path)
    {
        if (path.StartsWith(SnapshotPrefix, StringComparison.Ordinal))
        {
            var name = path[SnapshotPrefix.Length..];
            if (name == "index.json")
            {
                return (SnapshotIndex(), ContentTypes[".json"]);
            }

            return name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? Read(_snapshotDirectory, name) : (null, "");
        }

        return Read(_assetsDirectory, path is "/" or "" ? "index.html" : path.TrimStart('/'));
    }

    private byte[] SnapshotIndex() => SnapshotIndex(_snapshotDirectory);

    public static void Export(string snapshotDirectory, string assetsDirectory, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(assetsDirectory, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(assetsDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        var snapshot = Directory.CreateDirectory(Path.Combine(destination, "snapshot")).FullName;
        foreach (var file in Directory.EnumerateFiles(snapshotDirectory, "*.json"))
        {
            File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)), overwrite: true);
        }

        File.WriteAllBytes(Path.Combine(snapshot, "index.json"), SnapshotIndex(snapshotDirectory));
    }

    private static byte[] SnapshotIndex(string snapshotDirectory)
    {
        var extractions = Directory.EnumerateFiles(snapshotDirectory, "extraction-*.json")
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { extractions }));
    }

    private static (byte[]? Content, string Type) Read(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var inside = full.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (!inside || !File.Exists(full))
        {
            return (null, "");
        }

        return (File.ReadAllBytes(full), ContentTypes.GetValueOrDefault(Path.GetExtension(full), "application/octet-stream"));
    }
}
