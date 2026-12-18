using Seamline.Discovery;

namespace Seamline.UnitTests;

public class LouvainTests
{
    private static readonly WeightedEdge[] TwoTriangles =
    [
        new(0, 1, 1), new(1, 2, 1), new(0, 2, 1),
        new(3, 4, 1), new(4, 5, 1), new(3, 5, 1),
        new(2, 3, 1),
    ];

    [Fact]
    public void Separates_two_triangles_joined_by_a_bridge()
    {
        var partition = Louvain.Cluster(6, TwoTriangles);

        Assert.Equal(2, partition.Count);
        Assert.Equal([0, 0, 0, 1, 1, 1], partition.Community);
        Assert.Equal(5.0 / 14, partition.Modularity, 6);
    }

    [Fact]
    public void Is_deterministic_regardless_of_edge_order()
    {
        var forward = Louvain.Cluster(6, TwoTriangles);
        var reversed = Louvain.Cluster(6, TwoTriangles.Reverse().Select(e => new WeightedEdge(e.B, e.A, e.Weight)));

        Assert.Equal(forward.Community, reversed.Community);
        Assert.Equal(forward.Modularity, reversed.Modularity, 12);
    }

    [Fact]
    public void Heavy_bridges_merge_communities()
    {
        var edges = TwoTriangles.Select(e => e.A == 2 && e.B == 3 ? e with { Weight = 20 } : e);

        var partition = Louvain.Cluster(6, edges);

        Assert.Equal(partition.Community[2], partition.Community[3]);
    }

    [Fact]
    public void Lower_resolution_gives_fewer_communities()
    {
        var ring = Enumerable.Range(0, 12).Select(i => new WeightedEdge(i, (i + 1) % 12, 1)).ToList();

        var fine = Louvain.Cluster(12, ring, 2.0);
        var coarse = Louvain.Cluster(12, ring, 0.25);

        Assert.True(coarse.Count < fine.Count);
    }

    [Fact]
    public void Isolated_vertices_stay_alone()
    {
        var partition = Louvain.Cluster(4, [new WeightedEdge(0, 1, 1)]);

        Assert.Equal(3, partition.Count);
        Assert.Equal(partition.Community[0], partition.Community[1]);
        Assert.NotEqual(partition.Community[2], partition.Community[3]);
    }

    [Fact]
    public void Empty_graph_has_zero_modularity()
    {
        var partition = Louvain.Cluster(0, []);

        Assert.Equal(0, partition.Count);
        Assert.Equal(0, partition.Modularity);
    }
}
