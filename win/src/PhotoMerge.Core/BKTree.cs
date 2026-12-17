using System.Numerics;

namespace PhotoMerge;

/// BK-tree over Hamming distance. Replaces the N² comparison matrix: at 100k assets
/// that would be 5 billion pairs.
///
/// Multi-valued on purpose — many files legitimately share one dHash (a burst, a
/// wallpaper pack), and a duplicate key must not become a duplicate node.
public sealed class BKTree
{
    private readonly List<ulong> keys = new();
    private readonly List<List<int>> values = new();
    private readonly List<Dictionary<int, int>> children = new();
    private int? root;

    public int Count => values.Sum(v => v.Count);
    public int Nodes => keys.Count;

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    public void Add(ulong key, int value)
    {
        if (root is not { } cur)
        {
            keys.Add(key); values.Add(new List<int> { value }); children.Add(new Dictionary<int, int>()); root = 0;
            return;
        }
        while (true)
        {
            var d = Distance(key, keys[cur]);
            if (d == 0) { values[cur].Add(value); return; }
            if (children[cur].TryGetValue(d, out var next)) { cur = next; continue; }
            keys.Add(key); values.Add(new List<int> { value }); children.Add(new Dictionary<int, int>());
            children[cur][d] = keys.Count - 1;
            return;
        }
    }

    /// Every stored value whose key is within `radius` of `key`.
    public List<int> Query(ulong key, int radius)
    {
        var @out = new List<int>();
        if (root is not { } r) return @out;
        var stack = new List<int> { r };
        while (stack.Count > 0)
        {
            var node = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            var d = Distance(key, keys[node]);
            if (d <= radius) @out.AddRange(values[node]);
            int lo = d - radius, hi = d + radius;
            foreach (var (edge, child) in children[node])
                if (edge >= lo && edge <= hi) stack.Add(child);
        }
        return @out;
    }
}

/// Union-find, so a cluster is a connected component rather than a chain of pairs.
/// (A struct with mutating methods in Swift; a class here — it is never copied.)
public sealed class DisjointSet
{
    private readonly int[] parent;

    public DisjointSet(int n)
    {
        parent = new int[n];
        for (var i = 0; i < n; i++) parent[i] = i;
    }

    public int Find(int x)
    {
        var r = x;
        while (parent[r] != r) { parent[r] = parent[parent[r]]; r = parent[r]; }
        return r;
    }

    public void Union(int a, int b)
    {
        int ra = Find(a), rb = Find(b);
        if (ra != rb) parent[rb] = ra;
    }
}
