namespace PhotoMerge;

/// Live Photos and motion photos: a still and its short clip are one photograph,
/// not two (PLAN §7.1, M4).
///
/// Three rules, each from a real failure (BUILDLOG §2.11):
///  1. Apple's `ContentIdentifier` decides. It is written into both halves and is
///     the camera's own assertion of which movie belongs to which still.
///  2. A still has **at most one** companion. A long unrelated video that merely
///     shared a name was once attached beside the real clip — and took the name.
///  3. A name match is allowed only when neither side says otherwise: the movie
///     carries no identifier of its own, and it is short enough to be a clip.
public static class Companions
{
    public sealed record Side
    {
        public int Group { get; init; }                  // index into the stills' or movies' groups
        public HashSet<string> ContentIDs { get; init; } = new();
        public HashSet<string> Stems { get; init; } = new();          // directory + normalised stem, per member
        public double Duration { get; set; } = 0;
    }

    /// Longest clip a name alone may attach. Live Photos run ~1.5–3 s; Google's
    /// motion photos up to ~3 s; 6 s leaves room without admitting real videos.
    public const double MaxClipSeconds = 6.0;

    /// "IMG_1234.HEIC" and "IMG_1234.MOV"; "PXL_1.MP.jpg" and "PXL_1.MP";
    /// "UUID.heic" and "UUID_3.mov" (a Photos library's own naming).
    public static string Stem(string path)
    {
        var dir = Paths.Dir(path).ToLowerInvariant();
        var s = Paths.DropExt(Paths.FileName(path)).ToLowerInvariant();
        if (s.EndsWith(".mp", StringComparison.Ordinal)) s = s[..^3];
        if (s.EndsWith("_3", StringComparison.Ordinal)) s = s[..^2];
        // a key, never a path on disk: the separator is only there to keep the two apart
        return dir + "/" + s;
    }

    /// still group → (movie group, rule)
    public static Dictionary<int, (int Movie, string Rule)> Pair(IReadOnlyList<Side> stills, IReadOnlyList<Side> movies)
    {
        var @out = new Dictionary<int, (int Movie, string Rule)>();
        var taken = new HashSet<int>();

        // 1. content identifier
        var byID = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in stills) foreach (var id in s.ContentIDs) byID[id] = s.Group;
        foreach (var m in movies.OrderBy(x => x.Group))
        {
            var hits = new HashSet<int>();
            foreach (var id in m.ContentIDs) if (byID.TryGetValue(id, out var g)) hits.Add(g);
            if (hits.Count != 1) continue;
            var s = hits.First();
            if (@out.ContainsKey(s)) continue;
            @out[s] = (m.Group, "content identifier"); taken.Add(m.Group);
        }

        // 3. by name — only where no identifier says otherwise
        var byStem = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in stills)
        {
            if (@out.ContainsKey(s.Group) || s.ContentIDs.Count != 0) continue;
            foreach (var st in s.Stems) byStem[st] = s.Group;
        }
        foreach (var m in movies.OrderBy(x => x.Duration))
        {
            if (taken.Contains(m.Group) || m.ContentIDs.Count != 0 || !(m.Duration > 0) || !(m.Duration <= MaxClipSeconds)) continue;
            var hits = new HashSet<int>();
            foreach (var st in m.Stems) if (byStem.TryGetValue(st, out var g)) hits.Add(g);
            if (hits.Count != 1) continue;
            var s = hits.First();
            if (@out.ContainsKey(s)) continue;
            @out[s] = (m.Group, "same name, short clip"); taken.Add(m.Group);
        }
        return @out;
    }
}
