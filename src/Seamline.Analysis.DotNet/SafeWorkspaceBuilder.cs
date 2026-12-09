using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Seamline.Analysis.DotNet;

internal static partial class SafeWorkspaceBuilder
{
    private static readonly string[] ImplicitUsings =
        ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];

    private static readonly string[] WebImplicitUsings =
        ["System.Net.Http.Json", "Microsoft.AspNetCore.Builder", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Routing",
         "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Logging"];

    public static LoadedWorkspace Build(string entryPath, SafePackageResolver packages)
    {
        var root = Path.GetDirectoryName(entryPath)!;
        var projectPaths = ProjectsOf(entryPath);
        var workspace = new AdhocWorkspace();
        var solution = workspace.CurrentSolution;
        var failures = new List<LoadFailure>();
        var ids = projectPaths.ToDictionary(p => p, _ => ProjectId.CreateNewId(), StringComparer.OrdinalIgnoreCase);
        var frameworkReferences = FrameworkReferences(includeAspNet: false);
        var webReferences = FrameworkReferences(includeAspNet: true);
        var frameworkNames = Names(frameworkReferences);
        var webNames = Names(webReferences);
        var packageRequests = projectPaths.ToDictionary(p => p, PackagesOf, StringComparer.OrdinalIgnoreCase);

        var directReferences = projectPaths.ToDictionary(
            p => p,
            p => ProjectFile.Read(p).ProjectReferences.Select(r => r.Include).Where(ids.ContainsKey).ToList(),
            StringComparer.OrdinalIgnoreCase);

        foreach (var projectPath in projectPaths)
        {
            if (!File.Exists(projectPath))
            {
                failures.Add(new LoadFailure(projectPath, "Project file not found."));
                continue;
            }

            XDocument xml;
            try
            {
                xml = XDocument.Load(projectPath);
            }
            catch (System.Xml.XmlException ex)
            {
                failures.Add(new LoadFailure(projectPath, ex.Message));
                continue;
            }

            var directory = Path.GetDirectoryName(projectPath)!;
            var properties = new[] { xml }.Concat(DirectoryBuildProps(directory)).ToList();
            var isWeb = xml.Root?.Attribute("Sdk")?.Value.Contains("Web", StringComparison.OrdinalIgnoreCase) == true;
            var assemblyName = Property(properties, "AssemblyName") ?? Path.GetFileNameWithoutExtension(projectPath);
            var projectReferences = Transitive(projectPath, directReferences).Select(p => new ProjectReference(ids[p]));
            var defines = (Property(properties, "DefineConstants") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var info = ProjectInfo.Create(
                ids[projectPath], VersionStamp.Default, Path.GetFileNameWithoutExtension(projectPath), assemblyName, LanguageNames.CSharp,
                filePath: projectPath,
                compilationOptions: new CSharpCompilationOptions(
                    isWeb ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable),
                parseOptions: new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: ["NET", .. defines]),
                projectReferences: projectReferences,
                metadataReferences: [
                    .. isWeb ? webReferences : frameworkReferences,
                    .. packages.Resolve(
                        new[] { projectPath }.Concat(Transitive(projectPath, directReferences)).SelectMany(p => packageRequests.GetValueOrDefault(p) ?? []),
                        isWeb ? webNames : frameworkNames),
                ]);
            solution = solution.AddProject(info);

            foreach (var file in SourceFiles(directory))
            {
                solution = solution.AddDocument(DocumentId.CreateNewId(info.Id), Path.GetFileName(file), SourceText.From(File.ReadAllText(file)), filePath: file);
            }

            if (string.Equals(Property(properties, "ImplicitUsings"), "enable", StringComparison.OrdinalIgnoreCase))
            {
                var usings = isWeb ? [.. ImplicitUsings, .. WebImplicitUsings] : ImplicitUsings;
                var text = string.Concat(usings.Select(u => $"global using global::{u};\n"));
                solution = solution.AddDocument(DocumentId.CreateNewId(info.Id), "GlobalUsings.g.cs", SourceText.From(text), filePath: Path.Combine(directory, "obj", "GlobalUsings.g.cs"));
            }
        }

        var notes = packages.Missing.Count == 0
            ? []
            : new List<string> { $"{packages.Missing.Count} NuGet packages were not in the local cache and were not referenced: {string.Join(", ", packages.Missing.Distinct().Order(StringComparer.Ordinal).Take(10))}{(packages.Missing.Count > 10 ? ", ..." : string.Empty)}. Use --fetch-packages to download them as metadata." };
        return new LoadedWorkspace(solution, root, entryPath, AnalysisMode.Safe, failures, projectPaths) { Notes = notes };
    }

    public static IReadOnlyList<string> ProjectsOf(string entryPath)
    {
        var directory = Path.GetDirectoryName(entryPath)!;
        var extension = Path.GetExtension(entryPath).ToLowerInvariant();
        IEnumerable<string> relative = extension switch
        {
            ".csproj" => [Path.GetFileName(entryPath)],
            ".slnx" => XDocument.Load(entryPath).Descendants("Project").Select(e => e.Attribute("Path")?.Value ?? string.Empty),
            ".sln" => SlnProject().Matches(File.ReadAllText(entryPath)).Select(m => m.Groups[1].Value),
            _ => throw new ArgumentException($"Unsupported input '{entryPath}'. Expected .sln, .slnx or .csproj."),
        };

        return [.. relative
            .Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(p => Path.GetFullPath(Path.Combine(directory, p.Replace('\\', '/'))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<string> SourceFiles(string projectDirectory)
    {
        var nested = Directory.EnumerateFiles(projectDirectory, "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .Where(d => !string.Equals(d, projectDirectory, StringComparison.Ordinal))
            .ToList();

        return Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(f =>
            {
                var relative = Path.GetRelativePath(projectDirectory, f).Replace('\\', '/');
                return !relative.StartsWith("bin/", StringComparison.Ordinal)
                    && !relative.StartsWith("obj/", StringComparison.Ordinal)
                    && !nested.Exists(n => f.StartsWith(n + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            })
            .Order(StringComparer.Ordinal);
    }

    private static HashSet<string> Names(IEnumerable<MetadataReference> references) =>
        references.OfType<PortableExecutableReference>().Select(r => Path.GetFileNameWithoutExtension(r.FilePath!)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static List<PackageRequest> PackagesOf(string projectPath)
    {
        if (!File.Exists(projectPath))
        {
            return [];
        }

        var central = CentralPackageVersions.For(Path.GetDirectoryName(projectPath)!);
        return [.. ProjectFile.Read(projectPath).PackageReferences
            .Select(r => new PackageRequest(r.Include, SafePackageResolver.LowerBound(r.Version ?? central.GetValueOrDefault(r.Include) ?? string.Empty)))
            .Where(r => r.Version.Length > 0 && !r.Version.Contains('$', StringComparison.Ordinal) && !r.Version.Contains('*', StringComparison.Ordinal))];
    }

    private static string? Property(IEnumerable<XDocument> documents, string name) =>
        documents.Select(xml => xml.Descendants().FirstOrDefault(e => e.Name.LocalName == name && e.Parent?.Name.LocalName == "PropertyGroup")?.Value.Trim())
            .FirstOrDefault(v => v is not null);

    private static IEnumerable<XDocument> DirectoryBuildProps(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, "Directory.Build.props");
            if (!File.Exists(candidate))
            {
                continue;
            }

            XDocument? document = null;
            try
            {
                document = XDocument.Load(candidate);
            }
            catch (System.Xml.XmlException)
            {
            }

            if (document is not null)
            {
                yield return document;
            }

            if (!document?.ToString().Contains("GetPathOfFileAbove", StringComparison.Ordinal) ?? true)
            {
                yield break;
            }
        }
    }

    private static SortedSet<string> Transitive(string project, Dictionary<string, List<string>> direct)
    {
        var seen = new SortedSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(direct.GetValueOrDefault(project) ?? []);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (!string.Equals(next, project, StringComparison.OrdinalIgnoreCase) && seen.Add(next))
            {
                foreach (var child in direct.GetValueOrDefault(next) ?? [])
                {
                    pending.Push(child);
                }
            }
        }

        return seen;
    }

    private static List<MetadataReference> FrameworkReferences(bool includeAspNet)
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var directories = new List<string> { runtimeDirectory };
        if (includeAspNet)
        {
            var version = Path.GetFileName(runtimeDirectory);
            var aspNet = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", "Microsoft.AspNetCore.App", version));
            if (Directory.Exists(aspNet))
            {
                directories.Add(aspNet);
            }
        }

        return [.. directories
            .SelectMany(d => Directory.EnumerateFiles(d, "*.dll"))
            .Where(IsManagedAssembly)
            .Order(StringComparer.Ordinal)
            .Select(f => (MetadataReference)MetadataReference.CreateFromFile(f))];
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"Project\(""\{[^}]+\}""\)\s*=\s*""[^""]*"",\s*""([^""]+)""")]
    private static partial Regex SlnProject();
}
