using System.Net;
using System.Text.Json;
using Seamline.Cli;

namespace Seamline.IntegrationTests;

public sealed class DashboardServerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "seamline-dashboard-" + Guid.NewGuid().ToString("N"));
    private readonly DashboardServer _server;
    private readonly HttpClient _client = new();

    public DashboardServerTests()
    {
        var snapshot = Directory.CreateDirectory(Path.Combine(_root, ".seamline", "snapshots", "s_1")).FullName;
        var assets = Directory.CreateDirectory(Path.Combine(_root, "assets")).FullName;
        File.WriteAllText(Path.Combine(snapshot, "graph.json"), """{"nodes":[]}""");
        File.WriteAllText(Path.Combine(snapshot, "extraction-shop.inventory.json"), "{}");
        File.WriteAllText(Path.Combine(_root, ".seamline", "secret.json"), """{"secret":true}""");
        File.WriteAllText(Path.Combine(assets, "index.html"), "<!doctype html><title>Seamline</title>");
        _server = new DashboardServer(snapshot, assets);
        _server.Start(Random.Shared.Next(20000, 40000));
    }

    [Fact]
    public async Task ServesTheAppAtTheRoot()
    {
        using var response = await _client.GetAsync(_server.Address, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ServesSnapshotFilesAsJson()
    {
        using var response = await _client.GetAsync(new Uri(_server.Address!, "snapshot/graph.json"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ListsExtractionReportsInTheIndex()
    {
        var body = await _client.GetStringAsync(new Uri(_server.Address!, "snapshot/index.json"), TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        Assert.Equal(["extraction-shop.inventory.json"], document.RootElement.GetProperty("extractions").EnumerateArray().Select(e => e.GetString()));
    }

    [Theory]
    [InlineData("snapshot/..%2Fsecret.json")]
    [InlineData("snapshot/../secret.json")]
    [InlineData("..%2F.seamline%2Fsecret.json")]
    [InlineData("snapshot/missing.json")]
    public async Task RefusesPathsOutsideTheServedFolders(string path)
    {
        using var response = await _client.GetAsync(_server.Address + path, TestContext.Current.CancellationToken);
        Assert.False(response.IsSuccessStatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesWrites()
    {
        using var response = await _client.PostAsync(new Uri(_server.Address!, "snapshot/graph.json"), new StringContent("{}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public void ExportsAStaticSiteWithTheSnapshot()
    {
        var site = Path.Combine(_root, "site");
        DashboardServer.Export(Path.Combine(_root, ".seamline", "snapshots", "s_1"), Path.Combine(_root, "assets"), site);
        Assert.True(File.Exists(Path.Combine(site, "index.html")));
        Assert.True(File.Exists(Path.Combine(site, "snapshot", "graph.json")));
        Assert.Contains("extraction-shop.inventory.json", File.ReadAllText(Path.Combine(site, "snapshot", "index.json")), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(site, "snapshot", "secret.json")));
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
