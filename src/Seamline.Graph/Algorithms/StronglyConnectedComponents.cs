namespace Seamline.Graph.Algorithms;

public static class StronglyConnectedComponents
{
    public static IReadOnlyList<int[]> Find(CompactGraph graph)
    {
        var n = graph.Count;
        var index = new int[n];
        var low = new int[n];
        var onStack = new bool[n];
        Array.Fill(index, -1);

        var stack = new Stack<int>();
        var callStack = new Stack<(int Vertex, int NextChild)>();
        var components = new List<int[]>();
        var counter = 0;

        for (var root = 0; root < n; root++)
        {
            if (index[root] != -1)
            {
                continue;
            }

            callStack.Push((root, 0));
            while (callStack.Count > 0)
            {
                var (v, next) = callStack.Pop();
                if (next == 0)
                {
                    index[v] = low[v] = counter++;
                    stack.Push(v);
                    onStack[v] = true;
                }

                var successors = graph.Successors(v);
                var descended = false;
                for (var i = next; i < successors.Length; i++)
                {
                    var w = successors[i];
                    if (index[w] == -1)
                    {
                        callStack.Push((v, i + 1));
                        callStack.Push((w, 0));
                        descended = true;
                        break;
                    }

                    if (onStack[w])
                    {
                        low[v] = Math.Min(low[v], index[w]);
                    }
                }

                if (descended)
                {
                    continue;
                }

                if (low[v] == index[v])
                {
                    var component = new List<int>();
                    int w;
                    do
                    {
                        w = stack.Pop();
                        onStack[w] = false;
                        component.Add(w);
                    }
                    while (w != v);

                    component.Sort();
                    components.Add([.. component]);
                }

                if (callStack.Count > 0)
                {
                    var parent = callStack.Peek().Vertex;
                    low[parent] = Math.Min(low[parent], low[v]);
                }
            }
        }

        return components;
    }

    public static IReadOnlyList<int[]> Cycles(CompactGraph graph) =>
        [.. Find(graph)
            .Where(c => c.Length > 1)
            .OrderBy(c => c[0])];

    public static int[] ShortestCycleThrough(CompactGraph graph, int start, IReadOnlySet<int> within)
    {
        var previous = new Dictionary<int, int>();
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var v = queue.Dequeue();
            foreach (var w in graph.Successors(v))
            {
                if (!within.Contains(w))
                {
                    continue;
                }

                if (w == start)
                {
                    var path = new List<int> { v };
                    while (path[^1] != start)
                    {
                        path.Add(previous[path[^1]]);
                    }

                    path.Reverse();
                    return [.. path];
                }

                if (previous.TryAdd(w, v))
                {
                    queue.Enqueue(w);
                }
            }
        }

        return [start];
    }
}
