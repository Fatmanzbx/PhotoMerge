using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoMerge;

/// Google Takeout keeps capture time and GPS in `*.supplemental-metadata.json`
/// beside each file, often *instead of* in it. Ported from the Python CLI, whose
/// cascade matched 12,610 of 12,610 files on a real export (BUILDLOG §2.1).
///
/// Two `(n)` collision conventions coexist in one export:
///
///     IMG_0088 (1).jpeg  ->  IMG_0088 (1).jpeg.supplemental-metadata.json
///     IMG_0899(1).HEIC   ->  IMG_0899.HEIC.supplemental-metadata(1).json
///
/// and extension case need not agree, so every lookup is case-folded.
public static class Sidecar
{
    public sealed record Facts
    {
        public double? TakenUTC { get; set; }        // photoTakenTime — an instant, not a wall clock
        public double? Lat { get; set; }
        public double? Lon { get; set; }
        public string? Title { get; set; }           // the name the file had before export
    }

    public const string Supplemental = ".supplemental-metadata";
    public static readonly string[] EditSuffixes = { "-EFFECTS-edited", "-edited", "-EFFECTS" };

    /// A case-folded listing per directory, built once: sidecar lookup is thousands
    /// of near-misses, and stat-ing each would dominate the scan.
    public sealed class Index
    {
        private readonly Dictionary<string, Dictionary<string, string>> cache = new(StringComparer.Ordinal);
        private readonly object @lock = new();

        public Dictionary<string, string> Names(string dir)
        {
            lock (@lock)
            {
                if (cache.TryGetValue(dir, out var hit)) return hit;
                var idx = new Dictionary<string, string>(StringComparer.Ordinal);
                try
                {
                    foreach (var p in Directory.EnumerateFileSystemEntries(dir))
                    {
                        var n = Path.GetFileName(p);
                        idx[n.ToLowerInvariant()] = n;
                    }
                }
                catch { idx.Clear(); }
                cache[dir] = idx;
                return idx;
            }
        }

        public string? Get(string dir, string name) =>
            Names(dir).TryGetValue(name.ToLowerInvariant(), out var n) ? Paths.Join(dir, n) : null;

        public string? First(string dir, string prefix, string suffix)
        {
            var (p, s) = (prefix.ToLowerInvariant(), suffix.ToLowerInvariant());
            string? bestKey = null, best = null;
            foreach (var (k, v) in Names(dir))
            {
                if (!k.StartsWith(p, StringComparison.Ordinal) || !k.EndsWith(s, StringComparison.Ordinal)) continue;
                if (bestKey == null || string.CompareOrdinal(k, bestKey) < 0) { bestKey = k; best = v; }
            }
            return best == null ? null : Paths.Join(dir, best);
        }
    }

    private static readonly Regex collision = new(@"\((\d+)\)$", RegexOptions.CultureInvariant);

    /// The sidecar for one media file, and which rule of the cascade found it.
    public static (string Path, string Rule)? Find(string path, Index index)
    {
        var dir = Paths.Dir(path);
        var name = Paths.FileName(path);
        var ext = Paths.Ext(name);
        var stem = Paths.DropExt(name);

        // 1. the common shape, and the bare `.json` fallback
        if (index.Get(dir, name + Supplemental + ".json") is { } h1) return (h1, "exact");
        if (index.Get(dir, name + ".json") is { } h2) return (h2, "bare");
        // 2. a supplemental suffix truncated to fit a filename limit
        if (index.First(dir, prefix: name + ".supplemental", suffix: ".json") is { } h3) return (h3, "truncated");
        // 3. the collision number carried on the sidecar instead of the media
        var m = collision.Match(stem);
        if (m.Success)
        {
            var n = m.Value[1..^1];
            var @base = PhotoMerge.Names.TrimSpaces(stem[..m.Index]);
            foreach (var c in new[] { $"{@base}.{ext}{Supplemental}({n}).json", $"{@base}.{ext}({n}).json" })
                if (index.Get(dir, c) is { } h) return (h, "collision");
        }
        // 4. no extension, or a sidecar written against a different one
        if (index.First(dir, prefix: stem + ".", suffix: ".json") is { } h4 && !h4.EndsWith(name, StringComparison.Ordinal)) return (h4, "stem");
        // 5. motion photo still: X.MP.jpg carries another extension in its stem
        if (stem.ToLowerInvariant().EndsWith(".mp", StringComparison.Ordinal))
        {
            var @base = stem[..^3];
            if (index.First(dir, prefix: @base + ".", suffix: ".json") is { } h5) return (h5, "motion photo");
        }
        // 6. an edit inherits from its origin — Google ships no sidecar for edits
        foreach (var s in EditSuffixes)
        {
            if (!stem.ToLowerInvariant().EndsWith(s.ToLowerInvariant(), StringComparison.Ordinal)) continue;
            var origin = stem[..^s.Length];
            if (index.First(dir, prefix: origin + ".", suffix: ".json") is { } h6) return (h6, "edit of origin");
        }
        return null;
    }

    public static Facts? Parse(byte[] data)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(data); } catch { return null; }
        using (doc)
        {
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object) return null;
            var f = new Facts();
            if (obj.TryGetProperty("photoTakenTime", out var t) && t.ValueKind == JsonValueKind.Object
                && t.TryGetProperty("timestamp", out var s))
            {
                double? v = s.ValueKind == JsonValueKind.String ? Fmt.ParseDouble(s.GetString())
                    : s.ValueKind == JsonValueKind.Number ? s.GetDouble() : null;
                if (v is { } tv && tv > 0) f.TakenUTC = tv;
            }
            // geoDataExif is the camera's own fix; geoData may be a pin dropped by hand.
            // Google writes (0, 0) for "no location" — only that exact pair is absent.
            foreach (var key in new[] { "geoDataExif", "geoData" })
            {
                if (!obj.TryGetProperty(key, out var g) || g.ValueKind != JsonValueKind.Object) continue;
                if (!g.TryGetProperty("latitude", out var jla) || jla.ValueKind != JsonValueKind.Number) continue;
                if (!g.TryGetProperty("longitude", out var jlo) || jlo.ValueKind != JsonValueKind.Number) continue;
                double la = jla.GetDouble(), lo = jlo.GetDouble();
                if (la == 0 && lo == 0) continue;
                f.Lat = la; f.Lon = lo;
                break;
            }
            if (obj.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                f.Title = PhotoMerge.Names.TrimSpaces(title.GetString() ?? "");
            return f;
        }
    }
}
