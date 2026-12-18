using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Cli;
using Seamline.Discovery;

namespace Seamline.IntegrationTests;

public sealed class PolicyCheckTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "seamline-policy-" + Guid.NewGuid().ToString("N"));

    public async ValueTask InitializeAsync()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        await SnapshotWriter.WriteAsync(Path.Combine(_root, ".seamline"), "SampleApplication.slnx", result, findings, [], BoundaryDiscovery.Discover(result.Graph, result.Snapshot.Id), null, CancellationToken.None);
    }

    [Fact]
    public async Task Policy_violations_fail_the_check_and_are_written_to_sarif()
    {
        var policy = Write("policy.yaml", """
            version: 1
            rules:
              - id: ORD001
                name: Orders does not call Inventory directly
                severity: critical
                source: { namespace: "Shop.Orders*" }
                target: { namespace: "Shop.Inventory*" }
            """);
        var sarif = Path.Combine(_root, "results.sarif");

        var exit = await CheckCommand.RunAsync(_root, null, "critical", null, policy, sarif, json: true, noColor: true);

        Assert.Equal(ExitCodes.GateFailed, exit);
        using var log = JsonDocument.Parse(await File.ReadAllTextAsync(sarif, TestContext.Current.CancellationToken));
        var results = log.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().ToList();
        var violation = Assert.Single(results, r => r.GetProperty("ruleId").GetString() == "ORD001");
        Assert.Equal("error", violation.GetProperty("level").GetString());
        Assert.Contains("src/Shop.Orders/", violation.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString()!, StringComparison.Ordinal);
        Assert.Contains(results, r => r.GetProperty("ruleId").GetString() == "SL-CYCLE-001");
    }

    [Fact]
    public async Task Clean_policies_pass()
    {
        var policy = Write("clean.yaml", """
            version: 1
            rules:
              - id: PAY001
                source: { project: Shop.Payments }
                target: { project: Shop.Web }
            """);

        Assert.Equal(ExitCodes.Success, await CheckCommand.RunAsync(_root, null, "critical", null, policy, null, json: true, noColor: true));
    }

    [Fact]
    public async Task An_invalid_policy_is_a_usage_error_not_a_failed_check()
    {
        var policy = Write("broken.yaml", "version: 1\nrules: []\n");

        Assert.Equal(ExitCodes.UsageError, await CheckCommand.RunAsync(_root, null, "major", null, policy, null, json: true, noColor: true));
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }
}
