using System.Globalization;
using System.Text;

namespace PhotoMerge;

/// Place names, offline. 34,148 cities of 15,000+ people from GeoNames
/// (https://www.geonames.org, CC BY 4.0), bundled as Resources/places.tsv, so
/// "38.7251°N 9.1498°W" reads as "Lisbon, Portugal" and "Lisbon" can be typed
/// instead of looked up. Nothing is ever fetched: the app stays offline.
public static class Gazetteer
{
    public sealed record Place
    {
        public string Name { get; init; } = "";
        public string Ascii { get; init; } = "";
        public double Lat { get; init; }
        public double Lon { get; init; }
        public string Region { get; init; } = "";
        public string Country { get; init; } = "";
        public int Population { get; init; }
        public List<string> Local { get; init; } = new();              // Chinese, Japanese, Korean names
        public string Zone { get; set; } = "";            // IANA time zone, e.g. "Asia/Shanghai"
        /// The names as searched — case and accents folded — computed once at load.
        public List<string> Folded { get; set; } = new();
        public string Label => Country.Length == 0 || Country == Name ? Name : $"{Name}, {Country}";
        public string FullLabel =>
            string.Join(", ", new[] { Name, Region == Name ? "" : Region, Country }.Where(x => x.Length != 0));

        // Swift's synthesised Equatable compares the arrays by content.
        public bool Equals(Place? other) =>
            other is not null && Name == other.Name && Ascii == other.Ascii && Lat == other.Lat && Lon == other.Lon
            && Region == other.Region && Country == other.Country && Population == other.Population
            && Local.SequenceEqual(other.Local) && Zone == other.Zone && Folded.SequenceEqual(other.Folded);

        public override int GetHashCode() => HashCode.Combine(Name, Ascii, Lat, Lon, Region, Country, Population, Zone);
    }

    // MARK: loading

    public static string? Locate()
    {
        var candidates = new List<string> { Path.Combine(Platform.BaseDir, "places.tsv") };
        if (Environment.GetEnvironmentVariable("PM_PLACES") is { } e) candidates.Add(e);
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Resources", "places.tsv"));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// Loaded once, on first use. Empty (and every lookup nil) if the file is absent.
    public static List<Place> Places => places.Value;

    private static readonly Lazy<List<Place>> places = new(() =>
    {
        var @out = new List<Place>(35_000);
        string text;
        try
        {
            if (Locate() is not { } url) return @out;
            text = File.ReadAllText(url, Encoding.UTF8);
        }
        catch { return @out; }
        foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // a checkout on Windows may have turned the line ends into CR LF
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = line.Split('\t');
            if (f.Length < 8 || Fmt.ParseDouble(f[2]) is not { } la || Fmt.ParseDouble(f[3]) is not { } lo) continue;
            @out.Add(new Place
            {
                Name = f[0], Ascii = f[1].Length == 0 ? f[0] : f[1], Lat = la, Lon = lo,
                Region = f[4], Country = f[5], Population = Fmt.ParseInt(f[6]) ?? 0,
                Local = f[7].Length == 0 ? new List<string>() : f[7].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(),
                Zone = f.Length > 8 ? f[8] : "",
                Folded = new List<string> { Fold(f[0]), Fold(f[1].Length == 0 ? f[0] : f[1]) },
            });
        }
        return @out;
    });

    /// One-degree cells, so a nearest lookup looks at nine cells, not 34,000 places.
    private static readonly Lazy<Dictionary<int, List<int>>> grid = new(() =>
    {
        var g = new Dictionary<int, List<int>>();
        var all = Places;
        for (var i = 0; i < all.Count; i++)
        {
            var k = Cell(all[i].Lat, all[i].Lon);
            if (!g.TryGetValue(k, out var list)) g[k] = list = new List<int>();
            list.Add(i);
        }
        return g;
    });

    private static int Cell(double la, double lo) =>
        (int)(Math.Floor(la) + 90) * 1000 + (int)(Math.Floor(lo) + 180);

    // MARK: coordinate → name

    public static (Place Place, double Km)? Nearest(double lat, double lon)
    {
        var all = Places;
        if (all.Count == 0) return null;
        (Place, double)? best = null;
        int la = (int)(Math.Floor(lat) + 90), lo = (int)(Math.Floor(lon) + 180);
        for (var dla = -1; dla <= 1; dla++)
        {
            for (var dlo = -1; dlo <= 1; dlo++)
            {
                var k = (la + dla) * 1000 + ((lo + dlo + 360) % 360);
                if (!grid.Value.TryGetValue(k, out var cell)) continue;
                foreach (var i in cell)
                {
                    var p = all[i];
                    var d = Resolver.HaversineKM(lat, lon, p.Lat, p.Lon);
                    if (best == null || d < best.Value.Item2) best = (p, d);
                }
            }
        }
        return best is { } b ? (b.Item1, b.Item2) : null;
    }

    /// "Lisbon, Portugal"; "near …" a little way out; nil when nothing
    /// is within 60 km — the coordinates then say it better than a wrong name would.
    public static string? Describe(double lat, double lon)
    {
        if (Nearest(lat, lon) is not { } n) return null;
        if (n.Km <= 15) return n.Place.Label;
        if (n.Km <= 60) return L($"near {n.Place.Label}");
        return null;
    }

    // MARK: coordinate → time zone

    /// The civil offset where a photograph was taken, at the instant it was taken
    /// ("+08:00"), from the nearest town's time zone and the system's tz database —
    /// daylight saving and historical changes included. Nil unless a town is within
    /// `withinKM`: near a zone border, the nearest town may be across it.
    public static string? CivilOffset(double lat, double lon, double at, double withinKM = 25)
    {
        if (Nearest(lat, lon) is not { } n || !(n.Km <= withinKM) || n.Place.Zone.Length == 0) return null;
        double seconds;
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(n.Place.Zone);
            // `secondsFromGMT(for:)` is whole seconds
            seconds = Math.Truncate(tz.GetUtcOffset(Clock.Utc(at)).TotalSeconds);
        }
        catch { return null; }
        return Resolver.OffsetString(seconds);
    }

    // MARK: name → places

    /// Places whose name begins with what was typed — in English, without accents,
    /// or in Chinese, Japanese or Korean. Exact names first, then the most populous.
    public static List<Place> Search(string query, int limit = 8)
    {
        var q = Fold(Names.TrimSpaces(query));
        if (!(q.Length >= 2 || q.EnumerateRunes().Any(r => r.Value > 0x2E80))) return new List<Place>();
        List<Place> exact = new(), prefix = new();
        foreach (var p in Places)           // sorted by population already
        {
            var names = p.Folded.Concat(p.Local).ToList();
            if (names.Contains(q)) exact.Add(p);
            else if (names.Any(x => x.StartsWith(q, StringComparison.Ordinal))) prefix.Add(p);
            if (exact.Count >= limit) break;
        }
        return exact.Concat(prefix).Take(limit).ToList();
    }

    /// Swift's `folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: nil)`,
    /// as Foundation does it: full-width letters become plain ones, accents come off
    /// Latin, Greek and Cyrillic ("São Tomé" → "sao tome", "İ" → "i"), kana keep their
    /// voicing marks and Hangul stays composed, and case is folded ("ß" → "ss").
    private static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch0 in s)
        {
            var ch = ch0;
            // width: full-width ASCII, half-width katakana and Hangul
            if (ch >= 0xFF01 && ch <= 0xFF5E) ch = (char)(ch - 0xFEE0);
            else if ((ch >= 0xFF61 && ch <= 0xFF9D) || (ch >= 0xFFA0 && ch <= 0xFFDC))
            {
                var wide = ch.ToString().Normalize(NormalizationForm.FormKC);
                if (wide.Length == 1) ch = wide[0];
            }
            // kana and Hangul are not "letters with diacritics"
            if ((ch >= 0x3040 && ch <= 0x30FF) || (ch >= 0xAC00 && ch <= 0xD7A3) || ch < 0x00C0 || char.IsSurrogate(ch))
            {
                sb.Append(ch);
                continue;
            }
            foreach (var d in ch.ToString().Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark) sb.Append(d);
        }
        return sb.ToString().ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal);
    }
}
