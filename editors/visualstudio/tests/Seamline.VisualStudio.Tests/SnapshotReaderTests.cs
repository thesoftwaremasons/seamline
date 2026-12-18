using System.Text.Json;
using Seamline.VisualStudio.Snapshots;

namespace Seamline.VisualStudio.Tests;

public sealed class SnapshotReaderTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("seamline-vs-").FullName;

    [Fact]
    public void Findings_become_problems_at_their_evidence_locations()
    {
        var seamline = WriteSnapshot();

        Assert.Equal([seamline], SnapshotReader.FindSnapshotFolders(root));
        var snapshot = SnapshotReader.Load(seamline);

        Assert.Equal("s_1", snapshot.Id);
        Assert.Equal(3, snapshot.Findings);
        Assert.Equal(["f1", "f2", "x1"], snapshot.Problems.Select(problem => problem.FindingId));
        var cycle = snapshot.Problems[0];
        Assert.Equal(Path.Combine(root, "app", "src", "A.cs"), cycle.Span.File);
        Assert.Equal(3, cycle.Span.StartLine);
        Assert.Equal(Path.Combine(root, "app", "src", "B.cs"), Assert.Single(cycle.Related).File);
        Assert.Equal("Database query inside a loop: reads stock Suggested fix: Load once.", snapshot.Problems[1].Describe());
        Assert.Equal("Seamline: 3 findings, 3 with a location in code", snapshot.Summary);
    }

    [Fact]
    public void Build_output_and_hidden_folders_are_not_searched()
    {
        WriteSnapshot();
        foreach (var skipped in new[] { "bin", "obj", "node_modules", ".git" })
        {
            var folder = Path.Combine(root, skipped, ".seamline");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "latest.json"), "{}");
        }

        Assert.Equal([Path.Combine(root, "app", ".seamline")], SnapshotReader.FindSnapshotFolders(root));
    }

    [Fact]
    public void The_dashboard_address_is_read_from_the_command_output()
    {
        Assert.Equal("http://localhost:5179/", SnapshotReader.ParseDashboardAddress("Serving snapshot s_1 from x\nDashboard: http://localhost:5179/\n"));
        Assert.Null(SnapshotReader.ParseDashboardAddress("Serving snapshot"));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string WriteSnapshot()
    {
        var seamline = Path.Combine(root, "app", ".seamline");
        var directory = Path.Combine(seamline, "snapshots", "s_1");
        Directory.CreateDirectory(directory);
        Write(Path.Combine(seamline, "latest.json"), new { id = "s_1", path = "snapshots/s_1" });
        Write(Path.Combine(directory, "graph.json"), new
        {
            evidence = new object[]
            {
                new { id = "e1", location = Span("src/A.cs", 3) },
                new { id = "e2", location = Span("src/B.cs", 7) },
                new { id = "e3", location = Span("src/A.cs", 3) },
                new { id = "e4" },
            },
        });
        Write(Path.Combine(directory, "findings.json"), new
        {
            findings = new object[]
            {
                new { id = "f1", ruleId = "SL-CYCLE-001", title = "Namespace dependency cycle (2 members)", severity = "major", message = "A → B → A", evidence = new[] { "e1", "e2", "e3" } },
                new { id = "f2", ruleId = "SL-DATA-001", title = "Database query inside a loop", severity = "major", message = "reads stock", evidence = new[] { "e2" }, remediation = "Load once." },
                new { id = "f3", ruleId = "SL-COV-001", title = "Project failed to load", severity = "major", message = "Broken", evidence = new[] { "e4" } },
            },
        });
        Write(Path.Combine(directory, "extraction-shop.inventory.json"), new
        {
            findings = new[] { new { id = "x1", ruleId = "SL-EXT-001", title = "Call in a loop would cross the network", severity = "major", message = "N+1 over HTTP", evidence = new[] { "e1" } } },
        });
        return seamline;
    }

    private static object Span(string file, int line) => new { file, startLine = line, startColumn = 5, endLine = line, endColumn = 20 };

    private static void Write(string path, object content) => File.WriteAllText(path, JsonSerializer.Serialize(content));
}
