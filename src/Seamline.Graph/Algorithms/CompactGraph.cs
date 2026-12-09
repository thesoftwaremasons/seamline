namespace Seamline.Graph.Algorithms;

public sealed class CompactGraph
{
    private readonly int[] _offsets;
    private readonly int[] _targets;
    private readonly string[] _ids;
    private readonly Dictionary<string, int> _index;

    private CompactGraph(string[] ids, Dictionary<string, int> index, int[] offsets, int[] targets)
    {
        _ids = ids;
        _index = index;
        _offsets = offsets;
        _targets = targets;
    }

    public int Count => _ids.Length;

    public string IdOf(int vertex) => _ids[vertex];

    public int IndexOf(string id) => _index[id];

    public ReadOnlySpan<int> Successors(int vertex) => _targets.AsSpan(_offsets[vertex], _offsets[vertex + 1] - _offsets[vertex]);

    public static CompactGraph Build(IEnumerable<string> vertices, IEnumerable<(string Source, string Target)> arcs)
    {
        var ids = vertices.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var index = new Dictionary<string, int>(ids.Length, StringComparer.Ordinal);
        for (var i = 0; i < ids.Length; i++)
        {
            index[ids[i]] = i;
        }

        var pairs = new SortedSet<(int, int)>();
        foreach (var (source, target) in arcs)
        {
            if (index.TryGetValue(source, out var s) && index.TryGetValue(target, out var t))
            {
                pairs.Add((s, t));
            }
        }

        var offsets = new int[ids.Length + 1];
        foreach (var (s, _) in pairs)
        {
            offsets[s + 1]++;
        }

        for (var i = 0; i < ids.Length; i++)
        {
            offsets[i + 1] += offsets[i];
        }

        var targets = new int[pairs.Count];
        var cursor = (int[])offsets.Clone();
        foreach (var (s, t) in pairs)
        {
            targets[cursor[s]++] = t;
        }

        return new CompactGraph(ids, index, offsets, targets);
    }
}
