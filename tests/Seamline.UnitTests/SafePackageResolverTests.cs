using Microsoft.CodeAnalysis;
using Seamline.Analysis.DotNet;

namespace Seamline.UnitTests;

public sealed class SafePackageResolverTests : IDisposable
{
    private static readonly HashSet<string> NoFrameworkAssemblies = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _root = Directory.CreateTempSubdirectory("seamline-packages-").FullName;

    private string NugetCache => Path.Combine(_root, "home", ".nuget", "packages");

    private string SeamlineCache => Path.Combine(_root, "home", ".seamline", "packages");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Newtonsoft.Json", "13.0.3")]
    [InlineData("Microsoft.Extensions.Http", "10.0.1")]
    [InlineData("xunit.v3", "4.0.4")]
    [InlineData("System.Text.Json", "9.0.0-preview.7.24405.7")]
    [InlineData("My_Package-Core", "1.0.0.0+build.5")]
    public void Accepts_real_package_ids_and_versions(string id, string version)
    {
        Assert.True(PackageIdentity.IsValid(id, version));
    }

    [Theory]
    [InlineData("../../outside", "1.0.0")]
    [InlineData("..", "1.0.0")]
    [InlineData("a/b", "1.0.0")]
    [InlineData("a\\b", "1.0.0")]
    [InlineData("/etc", "1.0.0")]
    [InlineData("newtonsoft.json/13.0.3/newtonsoft.json.13.0.3.nupkg?/../../../x", "1.0.0")]
    [InlineData("Package", "../../../outside")]
    [InlineData("Package", "1.0.0/../..")]
    [InlineData("Package", "..")]
    [InlineData("", "1.0.0")]
    [InlineData("Package", "")]
    public void Rejects_ids_and_versions_that_are_not_plain_names(string id, string version)
    {
        Assert.False(PackageIdentity.IsValid(id, version));
    }

    [Fact]
    public void Resolves_a_package_from_the_local_cache()
    {
        PlantAssembly(Path.Combine(NugetCache, "good.package", "1.0.0"));

        var resolver = new SafePackageResolver(download: false, SeamlineCache, NugetCache);
        var references = resolver.Resolve([new PackageRequest("Good.Package", "1.0.0")], NoFrameworkAssemblies);

        Assert.Single(references);
        Assert.Empty(resolver.Missing);
    }

    [Theory]
    [InlineData("../../outside", "1.0.0")]
    [InlineData("Package", "../../../outside/1.0.0")]
    public void Never_reads_assemblies_outside_the_caches(string id, string version)
    {
        PlantAssembly(Path.Combine(_root, "home", "outside", "1.0.0"));
        PlantAssembly(Path.Combine(_root, "outside", "1.0.0"));

        var resolver = new SafePackageResolver(download: false, SeamlineCache, NugetCache);
        var references = resolver.Resolve([new PackageRequest(id, version)], NoFrameworkAssemblies);

        Assert.Empty(references);
        Assert.Contains(resolver.Missing, m => m.Contains("not a valid package id", StringComparison.Ordinal));
    }

    [Fact]
    public void Skips_dependencies_with_unsafe_ids_from_a_nuspec()
    {
        var package = Path.Combine(NugetCache, "good.package", "1.0.0");
        PlantAssembly(package);
        PlantAssembly(Path.Combine(_root, "home", "outside", "1.0.0"));
        File.WriteAllText(Path.Combine(package, "good.package.nuspec"), """
            <package><metadata><dependencies><group targetFramework="net10.0">
              <dependency id="../../outside" version="1.0.0" />
            </group></dependencies></metadata></package>
            """);

        var resolver = new SafePackageResolver(download: false, SeamlineCache, NugetCache);
        var references = resolver.Resolve([new PackageRequest("Good.Package", "1.0.0")], NoFrameworkAssemblies);

        Assert.Single(references);
        Assert.Contains(resolver.Missing, m => m.StartsWith("../../outside", StringComparison.Ordinal));
    }

    [Fact]
    public void Never_downloads_into_a_folder_outside_the_cache()
    {
        var resolver = new SafePackageResolver(download: true, SeamlineCache, NugetCache);
        var escape = "newtonsoft.json/13.0.3/newtonsoft.json.13.0.3.nupkg?/../../../../escaped";

        var references = resolver.Resolve([new PackageRequest(escape, "13.0.3")], NoFrameworkAssemblies);

        Assert.Empty(references);
        Assert.False(Directory.Exists(Path.Combine(_root, "escaped")));
        Assert.False(Directory.Exists(Path.Combine(_root, "home", "escaped")));
        Assert.False(Directory.Exists(SeamlineCache));
    }

    private static void PlantAssembly(string packageDirectory)
    {
        var lib = Directory.CreateDirectory(Path.Combine(packageDirectory, "lib", "net10.0")).FullName;
        File.Copy(typeof(SafePackageResolverTests).Assembly.Location, Path.Combine(lib, "Planted.dll"));
    }
}
