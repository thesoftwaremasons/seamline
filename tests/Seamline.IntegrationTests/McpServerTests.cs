using System.IO.Pipelines;
using System.Text.Json;
using Seamline.Analysis.DotNet;
using Seamline.Cli;
using Seamline.Discovery;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Mcp;
using Seamline.Migration;
using Seamline.Runtime;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Seamline.IntegrationTests;

public sealed class SnapshotFixture : IAsyncLifetime
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "seamline-mcp-" + Guid.NewGuid().ToString("N"));

    public AnalysisResult Result { get; private set; } = null!;

    public RuntimeReport Runtime { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        Result = result;
        Runtime = RuntimeAnalyzer.Analyze(result.Graph, result.Snapshot.Id, TraceReader.Read([Fixture.Traces]));
        await SnapshotWriter.WriteAsync(Root, "SampleApplication.slnx", result, findings.With(Runtime.Findings), [], BoundaryDiscovery.Discover(result.Graph, result.Snapshot.Id), Runtime, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(Root, recursive: true);
        return ValueTask.CompletedTask;
    }
}

public sealed class McpServerTests(SnapshotFixture snapshot) : IClassFixture<SnapshotFixture>, IAsyncDisposable
{
    private readonly Pipe _toServer = new();
    private readonly Pipe _toClient = new();
    private readonly CancellationTokenSource _stop = new();
    private McpServer? _server;
    private McpClient? _client;
    private Task? _running;

    [Fact]
    public async Task Every_tool_is_declared_read_only_and_closed_world()
    {
        var client = await ConnectAsync();

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            ["assess_extraction", "check_policy", "diff_snapshots", "explain_dependency", "find_nodes", "get_candidate_boundaries", "get_dependencies", "get_finding", "get_metrics", "get_overview", "get_runtime_evidence", "list_findings", "list_snapshots", "plan_migration"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t =>
        {
            Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.False(t.ProtocolTool.Annotations?.DestructiveHint);
            Assert.False(t.ProtocolTool.Annotations?.OpenWorldHint);
        });
    }

    [Fact]
    public void Restored_graph_matches_the_analysed_graph()
    {
        var restored = new SnapshotStore(snapshot.Root).Load().Graph;

        Assert.Equal(snapshot.Result.Graph.Nodes.Count, restored.Nodes.Count);
        Assert.Equal(snapshot.Result.Graph.Edges.Count, restored.Edges.Count);
        Assert.Equal(snapshot.Result.Graph.Evidence.Count, restored.Evidence.Count);
        Assert.True(Assert.IsType<long>(restored.Nodes.Single(n => n.Kind == NodeKind.Project && n.Name == "Shop.Broken").Attributes["compilationErrors"]) > 0);
        Assert.Equal(true, restored.Node("OrderService.PlaceAsync").Attributes["isAsync"]);
    }

    [Fact]
    public async Task Overview_reports_coverage_and_findings()
    {
        using var overview = await CallAsync("get_overview", []);

        var root = overview.RootElement;
        Assert.Equal(snapshot.Result.Snapshot.Id, root.GetProperty("snapshot").GetProperty("id").GetString());
        Assert.Equal("8/8", root.GetProperty("coverage").GetProperty("projectsLoaded").GetString());
        Assert.True(root.GetProperty("findings").GetProperty("byRule").TryGetProperty("SL-CYCLE-002", out _));
    }

    [Fact]
    public async Task Extraction_from_a_saved_snapshot_matches_live_analysis()
    {
        var graph = snapshot.Result.Graph;
        var live = ExtractionImpactAnalyzer.Analyze(graph, ModuleBoundary.Resolve(graph, "Shop.Inventory")!, snapshot.Result.Snapshot.Id);

        using var report = await CallAsync("assess_extraction", new() { ["module"] = "Shop.Inventory" });
        var ids = report.RootElement.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("id").GetString()).ToList();

        Assert.Equal(live.Findings.Select(f => f.Id), ids);
        Assert.Contains(live.Findings, f => f.RuleId == "SL-EXT-001");

        using var detail = await CallAsync("get_finding", new() { ["id"] = live.Findings.First(f => f.RuleId == "SL-EXT-001").Id });
        Assert.False(string.IsNullOrEmpty(detail.RootElement.GetProperty("remediation").GetString()));
        Assert.NotEmpty(detail.RootElement.GetProperty("evidence").EnumerateArray());
    }

    [Fact]
    public async Task Extraction_assumptions_can_be_overridden()
    {
        using var report = await CallAsync("assess_extraction", new() { ["module"] = "Shop.Inventory", ["loopIterations"] = 100, ["roundTripMs"] = 5 });

        var distributed = report.RootElement.GetProperty("distributed");
        Assert.Equal(100, distributed.GetProperty("assumptions").GetProperty("loopIterations").GetInt32());
        Assert.Equal(500, distributed.GetProperty("entries")[0].GetProperty("addedLatencyP50Ms").GetDouble());
        Assert.Contains(report.RootElement.GetProperty("findings").EnumerateArray(), f => f.GetProperty("ruleId").GetString() == "SL-DIST-001");
    }

    [Fact]
    public async Task Runtime_evidence_is_served_from_the_snapshot()
    {
        using var evidence = await CallAsync("get_runtime_evidence", []);

        var root = evidence.RootElement;
        Assert.Equal(snapshot.Runtime.Inputs.Spans, root.GetProperty("inputs").GetProperty("spans").GetInt32());
        Assert.Equal(["rtt=3", "rtt-p99=4"], root.GetProperty("calibration").GetProperty("assume").EnumerateArray().Select(a => a.GetString()));
        Assert.Contains(root.GetProperty("findings").EnumerateArray(), f => f.GetProperty("ruleId").GetString() == "SL-RUN-003");

        using var finding = await CallAsync("get_finding", new() { ["id"] = snapshot.Runtime.Findings.First(f => f.RuleId == "SL-RUN-001").Id });
        Assert.Equal("SL-RUN-001", finding.RootElement.GetProperty("ruleId").GetString());
    }

    [Fact]
    public async Task Explain_dependency_lists_the_looped_call_site()
    {
        using var explanation = await CallAsync("explain_dependency", new() { ["from"] = "Shop.Orders", ["to"] = "Shop.Inventory" });

        var sites = explanation.RootElement.GetProperty("edges").EnumerateArray().SelectMany(e => e.GetProperty("sites").EnumerateArray()).ToList();
        Assert.Contains(sites, s => s.TryGetProperty("loopDepth", out var depth) && depth.GetInt32() > 0 && s.GetProperty("location").GetString()!.StartsWith("src/Shop.Orders/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Project_dependencies_roll_up_to_projects()
    {
        using var dependencies = await CallAsync("get_dependencies", new() { ["node"] = "Shop.Orders" });

        var kinds = dependencies.RootElement.GetProperty("dependencies").EnumerateArray().Select(d => d.GetProperty("node").GetProperty("kind").GetString()).Distinct().ToList();
        Assert.DoesNotContain("method", kinds);
        Assert.Contains(dependencies.RootElement.GetProperty("dependencies").EnumerateArray(), d => d.GetProperty("node").GetProperty("name").GetString() == "Shop.Inventory");
    }

    [Fact]
    public async Task Candidate_boundaries_come_from_the_snapshot()
    {
        using var boundaries = await CallAsync("get_candidate_boundaries", []);

        var candidates = boundaries.RootElement.GetProperty("candidates").EnumerateArray().ToList();
        Assert.NotEmpty(candidates);
        var payments = candidates.Single(c => c.GetProperty("name").GetString() == "Shop.Payments");

        using var detail = await CallAsync("get_candidate_boundaries", new() { ["candidate"] = "shop.payments" });
        Assert.Equal(payments.GetProperty("types").GetInt32(), detail.RootElement.GetProperty("members").GetArrayLength());

        using var coarse = await CallAsync("get_candidate_boundaries", new() { ["resolution"] = 0.25 });
        Assert.True(coarse.RootElement.GetProperty("candidates").GetArrayLength() <= candidates.Count);
    }

    [Fact]
    public async Task Migration_plans_rank_projects_and_detail_one()
    {
        using var ranking = await CallAsync("plan_migration", []);
        var modules = ranking.RootElement.GetProperty("ranking").EnumerateArray().Select(r => r.GetProperty("module").GetString()).ToList();
        Assert.Contains("Shop.Inventory", modules);
        Assert.DoesNotContain("Shop.Web", modules);

        using var plan = await CallAsync("plan_migration", new() { ["module"] = "Shop.Inventory", ["weights"] = new[] { "tests=0" } });
        var patterns = plan.RootElement.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("pattern").GetString()).ToList();
        Assert.Contains("Strangler Fig", patterns);
        Assert.Equal(0, plan.RootElement.GetProperty("readiness").GetProperty("weights").GetProperty("tests").GetDouble());
    }

    [Fact]
    public async Task Policy_violations_are_listed_with_locations()
    {
        File.WriteAllText(Path.Combine(snapshot.Root, "policy.yaml"), """
            version: 1
            rules:
              - id: ORD001
                source: { namespace: "Shop.Orders*" }
                target: { namespace: "Shop.Inventory*" }
            """);

        using var result = await CallAsync("check_policy", new() { ["policy"] = Path.Combine(Path.GetFileName(snapshot.Root), "policy.yaml") });

        var violation = result.RootElement.GetProperty("violations")[0];
        Assert.Equal("ORD001", violation.GetProperty("ruleId").GetString());
        Assert.NotEmpty(violation.GetProperty("locations").EnumerateArray());

        var client = await ConnectAsync();
        var missing = await client.CallToolAsync("check_policy", new Dictionary<string, object?> { ["policy"] = "../outside.yaml" }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(missing.IsError);
    }

    [Fact]
    public async Task Drift_needs_two_snapshots_and_compares_one_with_itself_cleanly()
    {
        var client = await ConnectAsync();
        var single = await client.CallToolAsync("diff_snapshots", new Dictionary<string, object?>(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(single.IsError);

        var id = snapshot.Result.Snapshot.Id;
        using var same = await CallAsync("diff_snapshots", new() { ["base"] = id, ["head"] = id });
        Assert.False(same.RootElement.GetProperty("summary").GetProperty("hasStructuralDrift").GetBoolean());
    }

    [Fact]
    public async Task Unknown_names_are_reported_as_tool_errors()
    {
        var client = await ConnectAsync();

        var result = await client.CallToolAsync("get_dependencies", new Dictionary<string, object?> { ["node"] = "Nowhere" }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        Assert.Contains("find_nodes", Text(result), StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_running is not null)
        {
            await Task.WhenAny(_running, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }

        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        _stop.Dispose();
    }

    private async Task<JsonDocument> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        var client = await ConnectAsync();
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEqual(true, result.IsError);
        return JsonDocument.Parse(Text(result));
    }

    private async Task<McpClient> ConnectAsync()
    {
        if (_client is not null)
        {
            return _client;
        }

        var options = SeamlineServer.Options(new SnapshotStore(snapshot.Root));
        _server = McpServer.Create(new StreamServerTransport(_toServer.Reader.AsStream(), _toClient.Writer.AsStream()), options);
        _running = _server.RunAsync(_stop.Token);
        _client = await McpClient.CreateAsync(
            new StreamClientTransport(_toServer.Writer.AsStream(), _toClient.Reader.AsStream()),
            cancellationToken: TestContext.Current.CancellationToken);
        return _client;
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
}
