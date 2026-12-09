using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Seamline.Mcp;

public static class SeamlineServer
{
    public const string Instructions =
        "Seamline answers architecture questions about a .NET codebase from a saved analysis snapshot. "
        + "Every answer is backed by source locations. Nothing here changes code or runs it. "
        + "Start with get_overview. Use find_nodes to turn a name into an id, get_dependencies and explain_dependency to trace coupling, "
        + "list_findings and get_finding for cycles, N+1 queries and coverage gaps, and assess_extraction before proposing to split a project or namespace into a service. "
        + "Check the coverage section: findings only cover code that was resolved.";

    public static McpServerOptions Options(SnapshotStore store)
    {
        var tools = new SeamlineTools(store);
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var method in typeof(SeamlineTools).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null))
        {
            collection.Add(McpServerTool.Create(method, tools));
        }

        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "seamline", Version = Version },
            ServerInstructions = Instructions,
            ToolCollection = collection,
        };
    }

    public static string Version { get; } =
        typeof(SeamlineServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static async Task RunStdioAsync(SnapshotStore store, CancellationToken cancellationToken)
    {
        var options = Options(store);
        await using var server = McpServer.Create(new StdioServerTransport(options), options);
        await server.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
