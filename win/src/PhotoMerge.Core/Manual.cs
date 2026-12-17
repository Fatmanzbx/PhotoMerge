using System.Text.RegularExpressions;

namespace PhotoMerge;

/// Facts a person typed in for photographs that carry none: a day, a place, or
/// both, entered for many at once from the Fill in pane.
///
/// Stored by content hash, like every other choice, so they survive a rescan.
/// They never overrule what a file records: an entered day replaces only a missing
/// date or a file-date guess, an entered place only a missing or worked-out one.
public static class Manual
{
    public sealed record Entry
    {
        public string? Day { get; set; }            // "YYYY:MM:DD" — the precision asked for
        public double? Lat { get; set; }
        public double? Lon { get; set; }
        public bool Confirmed { get; set; } = false;       // the place was worked out by the app and accepted, not typed
    }

    /// A date entered to the day is written as noon: the convention for a date
    /// without a time, and the hour least likely to push it onto a neighbouring
    /// day in any timezone.
    public const string DayTime = "12:00:00";

    // MARK: parsing what people type

    private static readonly Regex hemisphere = new("[NSEW]", RegexOptions.CultureInvariant);

    /// `trimmingCharacters(in: .whitespaces)`: spaces and tabs, not newlines.
    private static string TrimSpaces(string s)
    {
        int i = 0, j = s.Length;
        while (i < j && IsSpace(s[i])) i++;
        while (j > i && IsSpace(s[j - 1])) j--;
        return s[i..j];
    }
    private static bool IsSpace(char ch) =>
        ch == '\t' || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.SpaceSeparator;

    /// `split(whereSeparator:)`, which drops empty pieces.
    private static List<string> SplitWhere(string s, Func<char, bool> isSeparator)
    {
        var out_ = new List<string>();
        var start = -1;
        for (var i = 0; i < s.Length; i++)
        {
            if (isSeparator(s[i]))
            {
                if (start >= 0) { out_.Add(s[start..i]); start = -1; }
            }
            else if (start < 0) start = i;
        }
        if (start >= 0) out_.Add(s[start..]);
        return out_;
    }

    /// "39.9042, 116.4074", "39.9042 116.4074", "39.9042N 116.4074E",
    /// "39°54'15\"N 116°24'27\"E", "-33.87, 151.21". Returns nil if it is not a real
    /// coordinate — out of range, or (0, 0), which is almost always "no location".
    public static (double Lat, double Lon)? Coordinate(string text)
    {
        var t = text.ToUpperInvariant()
            .Replace("º", "°").Replace("’", "'")
            .Replace("”", "\"").Replace("″", "\"")
            .Replace("′", "'");
        // split into the two halves: on a comma, else on a hemisphere letter, else whitespace
        var parts = SplitWhere(t, ch => ch == ',').Select(TrimSpaces).ToList();
        // no comma: split after the first hemisphere letter, whichever half it ends
        if (parts.Count != 2 && hemisphere.Match(t) is { Success: true } r
            && TrimSpaces(t[(r.Index + r.Length)..]).Length != 0)
        {
            var upper = r.Index + r.Length;
            parts = new List<string> { TrimSpaces(t[..upper]), TrimSpaces(t[upper..]) };
        }
        if (parts.Count != 2)
        {
            parts = SplitWhere(t, char.IsWhiteSpace);
        }
        if (parts.Count != 2 || Angle(parts[0]) is not { } a || Angle(parts[1]) is not { } b) return null;
        // Each half's own hemisphere letter sets its sign — before deciding which half is
        // which, or "9.1W, 38.7N" loses its W when the halves are swapped.
        if (parts[0].Contains('S') || parts[0].Contains('W')) a = -Math.Abs(a);
        if (parts[1].Contains('S') || parts[1].Contains('W')) b = -Math.Abs(b);
        // "116.4E 39.9N" — written the other way round
        var swapped = parts[0].Contains('E') || parts[0].Contains('W') || parts[1].Contains('N') || parts[1].Contains('S');
        var (la, lo) = swapped ? (b, a) : (a, b);
        if (!(la >= -90 && la <= 90) || !(lo >= -180 && lo <= 180) || (la == 0 && lo == 0)) return null;
        return (la, lo);
    }

    /// Decimal degrees, or degrees° minutes' seconds".
    private static double? Angle(string s)
    {
        var nums = new List<double>();
        foreach (var piece in SplitWhere(s, ch => !"0123456789.-".Contains(ch)))
            if (Fmt.ParseDouble(piece) is { } v) nums.Add(v);
        if (nums.Count == 0 || nums.Count > 3) return null;
        var d = nums[0];
        double m = nums.Count > 1 ? nums[1] : 0, sec = nums.Count > 2 ? nums[2] : 0;
        if (!(m >= 0 && m < 60 && sec >= 0 && sec < 60)) return null;
        return d < 0 ? d - m / 60 - sec / 3600 : d + m / 60 + sec / 3600;
    }

    // MARK: storage, by content hash

    public static Dictionary<int, Entry> Load(Catalog c)
    {
        var out_ = new Dictionary<int, Entry>();
        using var st = c.TryPrepare("""
            SELECT m.cluster_id, x.day, x.lat, x.lon, x.confirmed FROM manual_fact x
            JOIN file f ON f.sha256 = x.sha JOIN member m ON m.file_id = f.id;
            """);
        if (st != null)
        {
            while (st.Step())
            {
                var e = out_.TryGetValue(st.Int(0), out var had) ? had with { } : new Entry();
                if (st.Text(1) is { } d) e.Day = d;
                if (!st.IsNull(2)) { e.Lat = st.Double(2); e.Lon = st.Double(3); e.Confirmed = st.Int(4) != 0; }
                out_[st.Int(0)] = e;
            }
        }
        return out_;
    }

    /// Set the day and/or place for these clusters. A nil field is left as it was;
    /// `clearDay` / `clearPlace` remove what was entered.
    public static void Set(Catalog c, IReadOnlyList<int> clusters, string? day = null, double? lat = null, double? lon = null,
                           bool clearDay = false, bool clearPlace = false)
    {
        c.TryTransaction(() =>
        {
            using var shas = c.Prepare("SELECT f.sha256 FROM member m JOIN file f ON f.id = m.file_id WHERE m.cluster_id = ? AND f.sha256 IS NOT NULL;");
            using var ensure = c.Prepare("INSERT OR IGNORE INTO manual_fact(sha, set_at) VALUES(?,?);");
            using var setDay = c.Prepare("UPDATE manual_fact SET day = ?, set_at = ? WHERE sha = ?;");
            using var setPlace = c.Prepare("UPDATE manual_fact SET lat = ?, lon = ?, confirmed = 0, set_at = ? WHERE sha = ?;");
            var now = Clock.Now();
            foreach (var cid in clusters)
            {
                shas.Bind(1, cid);
                var hs = new List<string>();
                while (shas.Step()) { if (shas.Text(0) is { } h) hs.Add(h); }
                shas.Reset();
                foreach (var h in hs)
                {
                    ensure.Bind(1, h).Bind(2, now).Done(); ensure.Reset();
                    if (day != null) { setDay.Bind(1, day).Bind(2, now).Bind(3, h).Done(); setDay.Reset(); }
                    if (clearDay) { setDay.Bind(1, (string?)null).Bind(2, now).Bind(3, h).Done(); setDay.Reset(); }
                    if (lat != null && lon != null) { setPlace.Bind(1, lat).Bind(2, lon).Bind(3, now).Bind(4, h).Done(); setPlace.Reset(); }
                    if (clearPlace) { setPlace.Bind(1, (double?)null).Bind(2, (double?)null).Bind(3, now).Bind(4, h).Done(); setPlace.Reset(); }
                }
            }
            shas.Close(); ensure.Close(); setDay.Close(); setPlace.Close();
            c.Run("DELETE FROM manual_fact WHERE day IS NULL AND lat IS NULL;");
        });
    }

    /// Accept places the app worked out: each photograph's current place becomes a
    /// fact of its own, marked as confirmed rather than typed, so it reads
    /// "you confirmed it" and no longer waits for a look.
    public static void Confirm(Catalog c, IReadOnlyList<(int Cluster, double Lat, double Lon)> places)
    {
        c.TryTransaction(() =>
        {
            using var shas = c.Prepare("SELECT f.sha256 FROM member m JOIN file f ON f.id = m.file_id WHERE m.cluster_id = ? AND f.sha256 IS NOT NULL;");
            using var ensure = c.Prepare("INSERT OR IGNORE INTO manual_fact(sha, set_at) VALUES(?,?);");
            using var set = c.Prepare("UPDATE manual_fact SET lat = ?, lon = ?, confirmed = 1, set_at = ? WHERE sha = ?;");
            var now = Clock.Now();
            foreach (var p in places)
            {
                shas.Bind(1, p.Cluster);
                var hs = new List<string>();
                while (shas.Step()) { if (shas.Text(0) is { } h) hs.Add(h); }
                shas.Reset();
                foreach (var h in hs)
                {
                    ensure.Bind(1, h).Bind(2, now).Done(); ensure.Reset();
                    set.Bind(1, p.Lat).Bind(2, p.Lon).Bind(3, now).Bind(4, h).Done(); set.Reset();
                }
            }
            shas.Close(); ensure.Close(); set.Close();
        });
    }

    // MARK: places worked out, by area

    /// Places the app worked out rather than read — from the same day, a nearby
    /// photograph or the same folder — awaiting a look. Rules and entries are not.
    public const string WorkedOutSQL = "(r.place_source LIKE 'same day%' OR r.place_source LIKE 'nearest fix%' OR r.place_source LIKE 'same folder%')";
    public static bool IsWorkedOut(string placeSource) =>
        placeSource.StartsWith("same day", StringComparison.Ordinal) || placeSource.StartsWith("nearest fix", StringComparison.Ordinal) || placeSource.StartsWith("same folder", StringComparison.Ordinal);

    /// Rows gathered into areas: each row joins the first area whose centre is
    /// within `radiusKM`, else starts one. Largest areas first, and within an area
    /// the rows keep their time order. Pure, so it can be tested.
    public static List<List<Row>> Areas(IReadOnlyList<Row> rows, double radiusKM = 50)
    {
        var centres = new List<(double Lat, double Lon, int N)>();
        var groups = new List<List<Row>>();
        foreach (var r in rows)
        {
            if (r.Lat is not { } la || r.Lon is not { } lo) continue;
            var i = centres.FindIndex(x => Resolver.HaversineKM(x.Lat, x.Lon, la, lo) <= radiusKM);
            if (i >= 0)
            {
                var c = centres[i]; double n = c.N;
                centres[i] = ((c.Lat * n + la) / (n + 1), (c.Lon * n + lo) / (n + 1), c.N + 1);
                groups[i].Add(r);
            }
            else
            {
                centres.Add((la, lo, 1)); groups.Add(new List<Row> { r });
            }
        }
        return groups.OrderByDescending(g => g.Count).ToList();
    }

    // MARK: the grid's rows

    public sealed record Row
    {
        public int Id { get; init; }                     // cluster
        public string Path { get; init; } = "";
        public string? LocalTime { get; init; }
        public string TimeSource { get; init; } = "";
        public string PlaceSource { get; init; } = "";
        public double? Lat { get; set; } = null;
        public double? Lon { get; set; } = null;
        public bool NeedsDate => TimeSource == "none" || TimeSource.StartsWith("mtime", StringComparison.Ordinal) || TimeSource.Contains("date only", StringComparison.Ordinal);
        public bool NeedsPlace => PlaceSource == "none";
        /// A place the app worked out, not yet accepted or replaced.
        public bool WorkedOut => Manual.IsWorkedOut(PlaceSource);
        public bool Entered => TimeSource.StartsWith("you entered", StringComparison.Ordinal) || PlaceSource == "you entered it" || PlaceSource == "you confirmed it";
    }

    public enum Filter { Attention, Either, Date, Place, WorkedOut, Entered }

    /// `Filter.allCases`, in declaration order.
    public static readonly Filter[] FilterAllCases =
        { Filter.Attention, Filter.Either, Filter.Date, Filter.Place, Filter.WorkedOut, Filter.Entered };

    public static string RawValue(this Filter f) => f switch
    {
        Filter.Attention => "Needs a look",
        Filter.Either => "No date or no place",
        Filter.Date => "No date",
        Filter.Place => "No place",
        Filter.WorkedOut => "Place worked out",
        _ => "Filled in or accepted by you",
    };

    public static Filter? FilterFrom(string? s) => s switch
    {
        "Needs a look" => Filter.Attention,
        "No date or no place" => Filter.Either,
        "No date" => Filter.Date,
        "No place" => Filter.Place,
        "Place worked out" => Filter.WorkedOut,
        "Filled in or accepted by you" => Filter.Entered,
        _ => null,
    };

    public static string Id(this Filter f) => f.RawValue();

    public static string Sql(this Filter f) => f switch
    {
        Filter.Attention => $"({Filter.Either.Sql()} OR {Manual.WorkedOutSQL})",
        Filter.Either => "(r.time_source = 'none' OR r.time_source LIKE 'mtime%' OR r.time_source LIKE '%date only%' OR r.place_source = 'none')",
        Filter.Date => "(r.time_source = 'none' OR r.time_source LIKE 'mtime%' OR r.time_source LIKE '%date only%')",
        Filter.Place => "r.place_source = 'none'",
        Filter.WorkedOut => Manual.WorkedOutSQL,
        _ => "(r.time_source LIKE 'you entered%' OR r.place_source IN ('you entered it', 'you confirmed it'))",
    };

    /// Ordered by time, then by folder and name, so a trip's photographs sit
    /// together and can be selected as one sweep.
    public static List<Row> Rows(Catalog c, Filter filter)
    {
        var out_ = new List<Row>();
        using var st = c.TryPrepare($"""
            SELECT c.id, f.path, r.local_time, COALESCE(r.time_source,'none'), COALESCE(r.place_source,'none'), r.lat, r.lon
            FROM cluster c JOIN resolution r ON r.cluster_id = c.id
            JOIN member m ON m.cluster_id = c.id AND m.role = 'canonical'
            JOIN file f ON f.id = m.file_id
            WHERE {filter.Sql()}
            ORDER BY COALESCE(r.local_time, '9999'), f.rel_path;
            """);
        if (st != null)
        {
            while (st.Step())
            {
                out_.Add(new Row
                {
                    Id = st.Int(0), Path = st.Text(1) ?? "", LocalTime = st.Text(2),
                    TimeSource = st.Text(3) ?? "none", PlaceSource = st.Text(4) ?? "none",
                    Lat = st.DoubleOrNull(5), Lon = st.DoubleOrNull(6),
                });
            }
        }
        return out_;
    }

    // MARK: selection, as in Finder

    /// Plain click selects one; ⌘ toggles one; ⇧ selects the range from the anchor
    /// (⌘⇧ adds that range to what is selected). Pure, so it can be tested.
    public static (HashSet<int> Selected, int? Anchor) Click(HashSet<int> current, int? anchor, IReadOnlyList<int> order, int id,
                                                             bool command, bool shift)
    {
        if (shift && anchor is { } a)
        {
            int ai = -1, i = -1;
            for (var k = 0; k < order.Count; k++)
            {
                if (ai < 0 && order[k] == a) ai = k;
                if (i < 0 && order[k] == id) i = k;
            }
            if (ai >= 0 && i >= 0)
            {
                var ids = new HashSet<int>();
                for (var k = Math.Min(ai, i); k <= Math.Max(ai, i); k++) ids.Add(order[k]);
                if (command) ids.UnionWith(current);
                return (ids, a);
            }
        }
        if (command)
        {
            var s = new HashSet<int>(current);
            if (!s.Remove(id)) s.Add(id);
            return (s, id);
        }
        return (new HashSet<int> { id }, id);
    }
}
