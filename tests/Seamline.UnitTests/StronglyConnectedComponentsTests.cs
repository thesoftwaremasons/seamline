using Seamline.Graph.Algorithms;
using QuikGraph;
using QuikGraph.Algorithms;

namespace Seamline.UnitTests;

public class StronglyConnectedComponentsTests
{
    [Fact]
    public void Finds_two_cycles_and_ignores_acyclic_vertices()
    {
        var graph = CompactGraph.Build(
            ["a", "b", "c", "d", "e", "f"],
            [("a", "b"), ("b", "a"), ("b", "c"), ("c", "d"), ("d", "e"), ("e", "c"), ("e", "f")]);

        var cycles = StronglyConnectedComponents.Cycles(graph)
            .Select(c => string.Join(",", c.Select(graph.IdOf)))
            .ToList();

        Assert.Equal(["a,b", "c,d,e"], cycles);
    }

    [Fact]
    public void Handles_deep_chains_without_stack_overflow()
    {
        const int length = 200_000;
        var ids = Enumerable.Range(0, length).Select(i => $"v{i:D6}").ToArray();
        var arcs = Enumerable.Range(0, length).Select(i => (ids[i], ids[(i + 1) % length]));

        var components = StronglyConnectedComponents.Find(CompactGraph.Build(ids, arcs));

        Assert.Single(components);
        Assert.Equal(length, components[0].Length);
    }

    [Fact]
    public void Shortest_cycle_walks_back_to_start()
    {
        var graph = CompactGraph.Build(["a", "b", "c"], [("a", "b"), ("b", "c"), ("c", "a"), ("b", "a")]);
        var all = new HashSet<int> { 0, 1, 2 };

        var walk = StronglyConnectedComponents.ShortestCycleThrough(graph, graph.IndexOf("a"), all).Select(graph.IdOf);

        Assert.Equal(["a", "b"], walk);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Partitions_vertices_exactly_like_the_oracle(int seed)
    {
        var random = new Random(seed);
        var vertexCount = random.Next(5, 120);
        var ids = Enumerable.Range(0, vertexCount).Select(i => $"v{i:D3}").ToArray();
        var arcs = Enumerable.Range(0, vertexCount * 2)
            .Select(_ => (ids[random.Next(vertexCount)], ids[random.Next(vertexCount)]))
            .ToList();

        var graph = CompactGraph.Build(ids, arcs);
        var ours = StronglyConnectedComponents.Find(graph)
            .Select(c => string.Join(",", c.Select(graph.IdOf).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToList();

        var oracleGraph = new AdjacencyGraph<string, Edge<string>>();
        oracleGraph.AddVertexRange(ids);
        oracleGraph.AddEdgeRange(arcs.Select(a => new Edge<string>(a.Item1, a.Item2)));
        var assignment = new Dictionary<string, int>();
        oracleGraph.StronglyConnectedComponents(assignment);
        var oracle = assignment.GroupBy(kv => kv.Value)
            .Select(g => string.Join(",", g.Select(kv => kv.Key).Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(oracle, ours);
        Assert.Equal(vertexCount, ours.Sum(c => c.Split(',').Length));
    }
}
