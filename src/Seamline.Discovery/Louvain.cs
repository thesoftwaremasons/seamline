namespace Seamline.Discovery;

public sealed record WeightedEdge(int A, int B, double Weight);

public sealed record Partition(IReadOnlyList<int> Community, int Count, double Modularity);

public static class Louvain
{
    private const double MinimumGain = 1e-12;

    public static Partition Cluster(int vertices, IEnumerable<WeightedEdge> edges, double resolution = 1.0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(vertices);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resolution);

        var original = Level.FromEdges(vertices, edges);
        var membership = Enumerable.Range(0, vertices).ToArray();
        var level = original;

        while (true)
        {
            var local = MoveNodes(level, resolution);
            var (renumbered, count) = Renumber(local);
            if (count == level.Size)
            {
                break;
            }

            for (var v = 0; v < membership.Length; v++)
            {
                membership[v] = renumbered[membership[v]];
            }

            level = level.Aggregate(renumbered, count);
        }

        var (final, communities) = Renumber(membership);
        return new Partition(final, communities, Modularity(original, final, resolution));
    }

    public static double Modularity(int vertices, IEnumerable<WeightedEdge> edges, IReadOnlyList<int> community, double resolution = 1.0) =>
        Modularity(Level.FromEdges(vertices, edges), community, resolution);

    private static double Modularity(Level level, IReadOnlyList<int> community, double resolution)
    {
        if (level.TotalDegree == 0)
        {
            return 0;
        }

        var inside = new Dictionary<int, double>();
        var total = new Dictionary<int, double>();
        for (var v = 0; v < level.Size; v++)
        {
            var c = community[v];
            total[c] = total.GetValueOrDefault(c) + level.Degree[v];
            var within = level.SelfLoop[v];
            foreach (var (u, w) in level.Neighbours[v])
            {
                if (community[u] == c)
                {
                    within += w;
                }
            }

            inside[c] = inside.GetValueOrDefault(c) + within;
        }

        var m2 = level.TotalDegree;
        return total.Keys.Sum(c => (inside.GetValueOrDefault(c) / m2) - (resolution * Math.Pow(total[c] / m2, 2)));
    }

    private static int[] MoveNodes(Level level, double resolution)
    {
        var community = Enumerable.Range(0, level.Size).ToArray();
        var total = (double[])level.Degree.Clone();
        var m2 = level.TotalDegree;
        if (m2 == 0)
        {
            return community;
        }

        var links = new Dictionary<int, double>();
        var moved = true;
        for (var pass = 0; moved && pass < 100; pass++)
        {
            moved = false;
            for (var v = 0; v < level.Size; v++)
            {
                var current = community[v];
                var degree = level.Degree[v];
                links.Clear();
                foreach (var (u, w) in level.Neighbours[v])
                {
                    links[community[u]] = links.GetValueOrDefault(community[u]) + w;
                }

                total[current] -= degree;
                var best = current;
                var bestGain = links.GetValueOrDefault(current) - (resolution * total[current] * degree / m2);
                foreach (var (candidate, weight) in links.OrderBy(l => l.Key))
                {
                    var gain = weight - (resolution * total[candidate] * degree / m2);
                    if (gain > bestGain + MinimumGain)
                    {
                        best = candidate;
                        bestGain = gain;
                    }
                }

                total[best] += degree;
                if (best != current)
                {
                    community[v] = best;
                    moved = true;
                }
            }
        }

        return community;
    }

    private static (int[] Membership, int Count) Renumber(int[] community)
    {
        var map = new Dictionary<int, int>();
        var result = new int[community.Length];
        for (var v = 0; v < community.Length; v++)
        {
            if (!map.TryGetValue(community[v], out var id))
            {
                map[community[v]] = id = map.Count;
            }

            result[v] = id;
        }

        return (result, map.Count);
    }

    private sealed class Level
    {
        private Level(int size)
        {
            Size = size;
            Neighbours = new List<(int, double)>[size];
            for (var v = 0; v < size; v++)
            {
                Neighbours[v] = [];
            }

            SelfLoop = new double[size];
            Degree = new double[size];
        }

        public int Size { get; }

        public List<(int Vertex, double Weight)>[] Neighbours { get; }

        public double[] SelfLoop { get; }

        public double[] Degree { get; }

        public double TotalDegree { get; private set; }

        public static Level FromEdges(int vertices, IEnumerable<WeightedEdge> edges)
        {
            var merged = new SortedDictionary<(int, int), double>();
            var self = new double[vertices];
            foreach (var edge in edges)
            {
                if (edge.Weight <= 0 || edge.A < 0 || edge.B < 0 || edge.A >= vertices || edge.B >= vertices)
                {
                    continue;
                }

                if (edge.A == edge.B)
                {
                    self[edge.A] += 2 * edge.Weight;
                    continue;
                }

                var key = edge.A < edge.B ? (edge.A, edge.B) : (edge.B, edge.A);
                merged[key] = merged.GetValueOrDefault(key) + edge.Weight;
            }

            return Build(vertices, merged, self);
        }

        public Level Aggregate(int[] community, int count)
        {
            var merged = new SortedDictionary<(int, int), double>();
            var self = new double[count];
            for (var v = 0; v < Size; v++)
            {
                self[community[v]] += SelfLoop[v];
                foreach (var (u, w) in Neighbours[v])
                {
                    if (u <= v)
                    {
                        continue;
                    }

                    var (a, b) = (community[v], community[u]);
                    if (a == b)
                    {
                        self[a] += 2 * w;
                    }
                    else
                    {
                        var key = a < b ? (a, b) : (b, a);
                        merged[key] = merged.GetValueOrDefault(key) + w;
                    }
                }
            }

            return Build(count, merged, self);
        }

        private static Level Build(int size, SortedDictionary<(int, int), double> merged, double[] self)
        {
            var level = new Level(size);
            Array.Copy(self, level.SelfLoop, size);
            foreach (var ((a, b), w) in merged)
            {
                level.Neighbours[a].Add((b, w));
                level.Neighbours[b].Add((a, w));
            }

            for (var v = 0; v < size; v++)
            {
                level.Degree[v] = level.SelfLoop[v] + level.Neighbours[v].Sum(n => n.Weight);
            }

            level.TotalDegree = level.Degree.Sum();
            return level;
        }
    }
}
