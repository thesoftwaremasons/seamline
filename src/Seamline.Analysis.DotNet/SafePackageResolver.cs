using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace Seamline.Analysis.DotNet;

internal sealed record PackageRequest(string Id, string Version);

internal sealed class SafePackageResolver
{
    private static readonly string[] FrameworkPreference =
        ["net10.0", "net9.0", "net8.0", "net7.0", "net6.0", "net5.0", "netcoreapp3.1", "netstandard2.1", "netstandard2.0", "netstandard1.6", "netstandard1.3", "netstandard1.0"];

    private readonly HttpClient? _http;
    private readonly string _cache;
    private readonly string _nugetCache;
    private readonly Dictionary<string, IReadOnlyList<string>> _resolved = new(StringComparer.OrdinalIgnoreCase);

    public SafePackageResolver(bool download, string? cacheDirectory = null, string? nugetCacheDirectory = null)
    {
        _http = download ? new HttpClient { Timeout = TimeSpan.FromSeconds(60) } : null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _cache = cacheDirectory ?? Path.Combine(home, ".seamline", "packages");
        _nugetCache = nugetCacheDirectory ?? Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(home, ".nuget", "packages");
    }

    public List<string> Missing { get; } = [];

    public IReadOnlyList<MetadataReference> Resolve(IEnumerable<PackageRequest> packages, ISet<string> frameworkAssemblyNames)
    {
        var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<PackageRequest>(packages);
        while (pending.Count > 0)
        {
            var package = pending.Dequeue();
            if (!visited.Add(package.Id))
            {
                continue;
            }

            if (!PackageIdentity.IsValid(package.Id, package.Version))
            {
                Missing.Add($"{package.Id} {package.Version} (not a valid package id or version)");
                continue;
            }

            var directory = Locate(package);
            if (directory is null)
            {
                Missing.Add($"{package.Id} {package.Version}");
                continue;
            }

            foreach (var dll in Assemblies(directory))
            {
                var name = Path.GetFileNameWithoutExtension(dll);
                if (!frameworkAssemblyNames.Contains(name))
                {
                    files.TryAdd(name, dll);
                }
            }

            foreach (var dependency in Dependencies(directory))
            {
                pending.Enqueue(dependency);
            }
        }

        return [.. files.Values.Select(f => (MetadataReference)MetadataReference.CreateFromFile(f))];
    }

    private string? Locate(PackageRequest package)
    {
        var key = $"{package.Id}/{package.Version}";
        foreach (var root in new[] { _nugetCache, _cache })
        {
            var candidate = PackageDirectory(root, package);
            if (candidate is not null && Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return _http is null ? null : Download(package, key);
    }

    private string? Download(PackageRequest package, string key)
    {
        var id = package.Id.ToLowerInvariant();
        var version = package.Version.ToLowerInvariant();
        var target = PackageDirectory(_cache, package);
        if (target is null)
        {
            return null;
        }

        try
        {
            using var response = _http!.GetAsync(new Uri($"https://api.nuget.org/v3-flatcontainer/{id}/{version}/{id}.{version}.nupkg")).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var stream = response.Content.ReadAsStream();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var staging = target + ".partial";
            Directory.CreateDirectory(staging);
            foreach (var entry in archive.Entries.Where(IsMetadataEntry))
            {
                var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                if (!destination.StartsWith(Path.GetFullPath(staging) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(staging, recursive: true);
            }
            else
            {
                Directory.Move(staging, target);
            }

            return target;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
        {
            Missing.Add($"{key} ({ex.GetType().Name})");
            return null;
        }
    }

    private static string? PackageDirectory(string root, PackageRequest package)
    {
        var full = Path.GetFullPath(root);
        var directory = Path.GetFullPath(Path.Combine(full, package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant()));
        return directory.StartsWith(Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? directory : null;
    }

    private static bool IsMetadataEntry(ZipArchiveEntry entry) =>
        entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)
        || ((entry.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) || entry.FullName.StartsWith("ref/", StringComparison.OrdinalIgnoreCase))
            && entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<string> Assemblies(string directory)
    {
        if (_resolved.TryGetValue(directory, out var cached))
        {
            return cached;
        }

        IReadOnlyList<string> result = [];
        foreach (var kind in new[] { "ref", "lib" })
        {
            var root = Path.Combine(directory, kind);
            if (!Directory.Exists(root))
            {
                continue;
            }

            var best = FrameworkPreference.Select(tfm => Path.Combine(root, tfm)).FirstOrDefault(Directory.Exists);
            if (best is not null)
            {
                result = [.. Directory.GetFiles(best, "*.dll").Order(StringComparer.Ordinal)];
                break;
            }
        }

        _resolved[directory] = result;
        return result;
    }

    private static IEnumerable<PackageRequest> Dependencies(string directory)
    {
        var nuspec = Directory.EnumerateFiles(directory, "*.nuspec").FirstOrDefault();
        if (nuspec is null)
        {
            return [];
        }

        XDocument document;
        try
        {
            document = XDocument.Load(nuspec);
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }

        var groups = document.Descendants().Where(e => e.Name.LocalName == "group").ToList();
        var group = FrameworkPreference
            .Select(tfm => groups.FirstOrDefault(g => Normalize(g.Attribute("targetFramework")?.Value) == tfm))
            .FirstOrDefault(g => g is not null);
        var dependencies = group?.Elements() ?? document.Descendants().Where(e => e.Name.LocalName == "dependencies").Elements();

        return [.. dependencies
            .Where(e => e.Name.LocalName == "dependency" && e.Attribute("id") is not null && e.Attribute("version") is not null)
            .Select(e => new PackageRequest(e.Attribute("id")!.Value, LowerBound(e.Attribute("version")!.Value)))
            .Where(p => p.Version.Length > 0)];
    }

    private static string Normalize(string? framework) => (framework ?? string.Empty).ToLowerInvariant() switch
    {
        ".netstandard2.0" => "netstandard2.0",
        ".netstandard2.1" => "netstandard2.1",
        var f when f.StartsWith("net", StringComparison.Ordinal) && f.Contains('.', StringComparison.Ordinal) => f.Split('-')[0],
        var f => f,
    };

    public static string LowerBound(string range) => PackageVersionRange.LowerBound(range);
}

public static partial class PackageIdentity
{
    public static bool IsValid(string id, string version) => id.Length <= 100 && Id().IsMatch(id) && version.Length <= 64 && Version().IsMatch(version);

    [GeneratedRegex(@"^[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*$")]
    private static partial Regex Id();

    [GeneratedRegex(@"^[0-9]+(?:\.[0-9]+){0,3}(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$")]
    private static partial Regex Version();
}

public static class PackageVersionRange
{
    public static string LowerBound(string range)
    {
        var trimmed = range.Trim().TrimStart('[', '(').TrimEnd(']', ')');
        return trimmed.Split(',')[0].Trim();
    }
}

internal static class CentralPackageVersions
{
    public static Dictionary<string, string> For(string projectDirectory)
    {
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var current = new DirectoryInfo(projectDirectory); current is not null; current = current.Parent)
        {
            var file = Path.Combine(current.FullName, "Directory.Packages.props");
            if (!File.Exists(file))
            {
                continue;
            }

            try
            {
                foreach (var item in XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "PackageVersion"))
                {
                    var id = item.Attribute("Include")?.Value;
                    var version = item.Attribute("Version")?.Value;
                    if (id is not null && version is not null && !version.Contains('$', StringComparison.Ordinal))
                    {
                        versions.TryAdd(id, version);
                    }
                }
            }
            catch (System.Xml.XmlException)
            {
            }

            break;
        }

        return versions;
    }
}
