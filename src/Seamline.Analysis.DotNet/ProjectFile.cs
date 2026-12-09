using System.Xml;
using System.Xml.Linq;

namespace Seamline.Analysis.DotNet;

internal sealed record ProjectFileReference(string Include, string? Version, int Line);

internal sealed record ProjectFile(IReadOnlyList<ProjectFileReference> ProjectReferences, IReadOnlyList<ProjectFileReference> PackageReferences)
{
    public static ProjectFile Read(string path)
    {
        try
        {
            var xml = XDocument.Load(path, LoadOptions.SetLineInfo);
            var directory = Path.GetDirectoryName(path)!;
            return new ProjectFile(
                [.. Items(xml, "ProjectReference").Select(r => r with { Include = Path.GetFullPath(Path.Combine(directory, r.Include.Replace('\\', '/'))) })],
                [.. Items(xml, "PackageReference")]);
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
