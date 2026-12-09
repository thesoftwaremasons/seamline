using Seamline.Graph.Model;

namespace Seamline.UnitTests;

internal static class TestGraphs
{
    private static readonly EvidenceProducer Producer = new("test", "0.0.0");

    public static Evidence EvidenceAt(string file, int line, string subject) =>
        new(StableId.ForEvidence("test.fact", new SourceLocation(file, line, 1, line, 10), subject),
            EvidenceCategory.CompilerResolved, "test.fact", Producer, new SourceLocation(file, line, 1, line, 10), subject);

    public static Node Type(ArchitectureGraph graph, string ns, string name)
    {
        var project = graph.AddNode(NodeKind.Project, "proj:App.csproj", "App");
        var nsNode = graph.AddNode(NodeKind.Namespace, $"ns:App:{ns}", ns, project.Id);
        return graph.AddNode(NodeKind.Class, $"App|T:{ns}.{name}", name, nsNode.Id);
    }

    public static Edge Uses(ArchitectureGraph graph, Node from, Node to, int line = 1) =>
        graph.AddOccurrence(from.Id, EdgeKind.References, to.Id, EvidenceAt("a.cs", line, $"{from.Key}->{to.Key}"));
}
