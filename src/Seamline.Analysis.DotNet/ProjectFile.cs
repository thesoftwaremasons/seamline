using System.Xml;
using System.Xml.Linq;

namespace Seamline.Analysis.DotNet;

internal sealed record ProjectFileReference(string Include, string? Version, int Line);

internal sealed record ProjectFile(IReadOnlyList<ProjectFileReference> ProjectReferences, IReadOnlyList<ProjectFileReference> PackageReferences, bool IsTest = false)
{
    private static readonly string[] TestPackagePrefixes = ["Microsoft.NET.Test.Sdk", "xunit", "MSTest", "NUnit", "TUnit"];

    public static ProjectFile Read(string path)
    {
        try
        {
            var xml = XDocument.Load(path, LoadOptions.SetLineInfo);
            var directory = Path.GetDirectoryName(path)!;
            var packages = Items(xml, "PackageReference").ToList();
            var isTest = xml.Root?.Attribute("Sdk")?.Value.Contains("MSTest.Sdk", StringComparison.OrdinalIgnoreCase) == true
                || xml.Descendants().Any(e => e.Name.LocalName == "IsTestProject" && string.Equals(e.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                || packages.Exists(p => Array.Exists(TestPackagePrefixes, prefix => p.Include.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
            return new ProjectFile(
                [.. Items(xml, "ProjectReference").Select(r => r with { Include = Path.GetFullPath(Path.Combine(directory, r.Include.Replace('\\', '/'))) })],
                packages,
                isTest);
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            return new ProjectFile([], []);
        }
    }

    private static IEnumerable<ProjectFileReference> Items(XDocument xml, string name) =>
        xml.Descendants()
            .Where(e => e.Name.LocalName == name && e.Attribute("Include") is not null)
            .Select(e => new ProjectFileReference(
                e.Attribute("Include")!.Value,
                e.Attribute("Version")?.Value ?? e.Elements().FirstOrDefault(c => c.Name.LocalName == "Version")?.Value,
                ((IXmlLineInfo)e).LineNumber));
}
