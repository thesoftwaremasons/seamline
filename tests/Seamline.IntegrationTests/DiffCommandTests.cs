using Seamline.Analysis.DotNet;
using Seamline.Cli;
using Seamline.Discovery;
using Seamline.Graph.Model;
using Seamline.Mcp;

namespace Seamline.IntegrationTests;

public sealed class DiffCommandTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "seamline-diff-" + Guid.NewGuid().ToString("N"));

    public async ValueTask InitializeAsync()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        await SnapshotWriter.WriteAsync(_root, "SampleApplication.slnx", result, findings, [], BoundaryDiscovery.Discover(result.Graph, result.Snapshot.Id), null, CancellationToken.None);
        await Task.Delay(20, TestContext.Current.CancellationToken);

        var (changed, changedFindings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        var payments = changed.Graph.Nodes.Single(n => n.Kind == NodeKind.Project && n.Name == "Shop.Payments");
        var web = changed.Graph.Nodes.Single(n => n.Kind == NodeKind.Project && n.Name == "Shop.Web");
        changed.Graph.AddOccurrence(payments.Id, EdgeKind.DependsOn, web.Id, changed.Graph.Evidence.First());
        await SnapshotWriter.WriteAsync(_root, "SampleApplication.slnx", changed with { Snapshot = changed.Snapshot with { Id = "s_changed" } }, changedFindings, [], BoundaryDiscovery.Discover(changed.Graph, "s_changed"), null, CancellationToken.None);
    }

    [Fact]
    public void Compares_the_latest_snapshot_with_the_one_before()
    {
        var store = new SnapshotStore(_root);
        var head = DiffCommand.Load(store, null);
        var before = DiffCommand.Previous(store, head);

        var report = Seamline.Drift.DriftAnalyzer.Compare(DiffCommand.State(before), DiffCommand.State(head));
        var markdown = DiffCommand.Markdown(report);

        Assert.Equal("s_changed", head.Manifest.SnapshotId);
        Assert.Contains(report.AddedDependencies, d => d is { Level: "project", Source: "Shop.Payments", Target: "Shop.Web" });
        Assert.Contains("| project | Shop.Payments | Shop.Web |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fail_on_drift_sets_the_exit_code()
    {
        Assert.Equal(ExitCodes.GateFailed, await DiffCommand.RunAsync(_root, null, null, "json", failOnDrift: true, noColor: true));
        Assert.Equal(ExitCodes.Success, await DiffCommand.RunAsync(_root, null, null, "json", failOnDrift: false, noColor: true));
        Assert.Equal(ExitCodes.UsageError, await DiffCommand.RunAsync(_root, "s_missing", null, "json", failOnDrift: false, noColor: true));
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }
}
