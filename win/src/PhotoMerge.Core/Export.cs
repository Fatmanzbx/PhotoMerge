using System.Globalization;
using System.Text;

namespace PhotoMerge;

/// The findings, as a file the person chose. One record per asset: what it is,
/// which copy is kept, every duplicate, and each fact with where it came from.
///
/// This is the only thing v1 writes outside its own catalog, and it writes only
/// to the path picked in a save panel — never beside or over a photograph.
public static class Export
{
    public sealed record Record
    {
        public int Asset { get; set; }
        public string Kept { get; set; } = "";
        public List<string> Duplicates { get; set; } = new();
        /// The motion clip of a Live Photo or motion photo — part of the photograph.
        public string? Companion { get; set; } = null;
        public long RecoverableBytes { get; set; }
        public string? LocalTime { get; set; }
        public string? UtcOffset { get; set; }
        /// ISO 8601 in UTC — present only when the zone is known. A wall clock with
        /// no zone is not an instant, and exporting one as UTC would invent it.
        public string? InstantUTC { get; set; }
        public string TimeSource { get; set; } = "";
        public string ZoneSource { get; set; } = "";
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public string PlaceSource { get; set; } = "";
        /// The nearest town, from the offline gazetteer — a convenience for reading.
        public string? PlaceName { get; set; } = null;

        // The list is compared by its contents, as Swift's Equatable does.
        public bool Equals(Record? other) =>
            other is not null
            && Asset == other.Asset && Kept == other.Kept
            && Duplicates.SequenceEqual(other.Duplicates)
            && Companion == other.Companion && RecoverableBytes == other.RecoverableBytes
            && LocalTime == other.LocalTime && UtcOffset == other.UtcOffset
            && InstantUTC == other.InstantUTC && TimeSource == other.TimeSource
            && ZoneSource == other.ZoneSource && Nullable.Equals(Latitude, other.Latitude)
            && Nullable.Equals(Longitude, other.Longitude) && PlaceSource == other.PlaceSource
            && PlaceName == other.PlaceName;

        public override int GetHashCode() => HashCode.Combine(Asset, Kept, Duplicates.Count, LocalTime, InstantUTC);
    }

    /// `ISO8601DateFormatter` in UTC: whole seconds, fractions dropped downwards.
    private static string Iso(double epoch) =>
        Clock.Utc(Math.Floor(epoch)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static List<Record> Records(Catalog c)
    {
        var byAsset = new Dictionary<int, Record>();
        using var st = c.TryPrepare("""
            SELECT c.id, c.wasted, m.role, f.path, r.local_time, r.utc_offset, r.instant,
                   r.time_source, r.zone_source, r.lat, r.lon, r.place_source
            FROM cluster c JOIN member m ON m.cluster_id = c.id JOIN file f ON f.id = m.file_id
            LEFT JOIN resolution r ON r.cluster_id = c.id
            ORDER BY c.id, CASE m.role WHEN 'canonical' THEN 0 ELSE 1 END, f.path;
            """);
        if (st == null) return new List<Record>();
        while (st.Step())
        {
            var id = st.Int(0);
            var path = st.Text(3) ?? "";
            var role = st.Text(2) ?? "";
            if (byAsset.TryGetValue(id, out var rec))
            {
                switch (role)
                {
                    case "canonical": rec.Kept = path; break;
                    case "companion": rec.Companion = path; break;
                    default: rec.Duplicates.Add(path); break;
                }
                continue;
            }
            string? instant = st.IsNull(6) ? null : Iso(st.Double(6));
            byAsset[id] = new Record
            {
                Asset = id,
                Kept = role == "canonical" ? path : "",
                Duplicates = role == "duplicate" ? new List<string> { path } : new List<string>(),
                Companion = role == "companion" ? path : null,
                RecoverableBytes = st.Long(1),
                // a time shown in UTC for want of a zone is not a local time
                LocalTime = (st.Text(7) ?? "").EndsWith("shown in UTC", StringComparison.Ordinal) ? null
                    : st.Text(4) is { } lt ? IsoLocal(lt) : null,
                UtcOffset = st.Text(5),
                InstantUTC = instant,
                TimeSource = st.Text(7) ?? "none", ZoneSource = st.Text(8) ?? "none",
                Latitude = st.DoubleOrNull(9),
                Longitude = st.DoubleOrNull(10),
                PlaceSource = st.Text(11) ?? "none",
                PlaceName = st.IsNull(9) ? null : Gazetteer.Describe(st.Double(9), st.Double(10)),
            };
        }
        st.Close();
        return byAsset.Values.OrderBy(r => r.Asset).ToList();
    }

    /// "2021:03:07 14:22:31" → "2021-03-07T14:22:31", the form spreadsheets parse.
    public static string IsoLocal(string exif)
    {
        if (exif.Length < 19) return exif;
        var s = exif.ToCharArray();
        s[4] = '-'; s[7] = '-'; s[10] = 'T';
        return new string(s);
    }

    // MARK: CSV

    public static readonly List<string> Columns = new()
    {
        "asset", "kept", "duplicates", "companion", "recoverable_bytes", "local_time",
        "utc_offset", "instant_utc", "time_source", "zone_source",
        "latitude", "longitude", "place_source", "place_name",
    };

    /// RFC 4180. Duplicate paths share one cell, separated by a newline inside the
    /// quotes — a character no filename separator would ever be confused with.
    public static string Csv(IReadOnlyList<Record> rs)
    {
        var out_ = new StringBuilder(string.Join(",", Columns) + "\r\n");
        foreach (var r in rs)
        {
            // Only text that came from outside — paths — is defused. Offsets and
            // coordinates are formatted here and legitimately start with "-".
            var cells = new List<string>
            {
                r.Asset.ToString(CultureInfo.InvariantCulture), Field(r.Kept, defuse: true),
                Field(string.Join("\n", r.Duplicates), defuse: true),
                Field(r.Companion ?? "", defuse: true),
                r.RecoverableBytes.ToString(CultureInfo.InvariantCulture), r.LocalTime ?? "", r.UtcOffset ?? "",
                r.InstantUTC ?? "", Field(r.TimeSource), Field(r.ZoneSource),
                r.Latitude is { } la ? la.ToString("F6", CultureInfo.InvariantCulture) : "",
                r.Longitude is { } lo ? lo.ToString("F6", CultureInfo.InvariantCulture) : "",
                Field(r.PlaceSource), Field(r.PlaceName ?? ""),
            };
            out_.Append(string.Join(",", cells)).Append("\r\n");
        }
        return out_.ToString();
    }

    public static string Field(string s, bool defuse = false)
    {
        // A leading = + - @ makes a spreadsheet evaluate the cell as a formula. A
        // path is data, so it is quoted and prefixed rather than executed.
        var risky = defuse && s.Length > 0 && "=+-@".Contains(s[0]);
        var needsQuotes = risky || s.Any(ch => ch == ',' || ch == '"' || ch == '\n' || ch == '\r');
        if (!needsQuotes) return s;
        var body = (risky ? "'" : "") + s.Replace("\"", "\"\"");
        return "\"" + body + "\"";
    }

    // MARK: JSON

    /// The bytes Swift's `JSONEncoder` writes with `.prettyPrinted, .sortedKeys,
    /// .withoutEscapingSlashes`: two-space indent, `"key" : value`, keys in order,
    /// absent optionals left out, an empty array as "[", a blank line, "]".
    public static byte[] Json(IReadOnlyList<Record> rs)
    {
        var sb = new StringBuilder("[\n");
        for (var i = 0; i < rs.Count; i++)
        {
            var r = rs[i];
            if (i > 0) sb.Append(",\n");
            sb.Append("  {\n");
            var first = true;
            void Key(string k)
            {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("    \"").Append(k).Append("\" : ");
            }
            Key("asset"); sb.Append(r.Asset.ToString(CultureInfo.InvariantCulture));
            if (r.Companion != null) { Key("companion"); JsonString(sb, r.Companion); }
            Key("duplicates");
            sb.Append("[\n");
            for (var d = 0; d < r.Duplicates.Count; d++)
            {
                if (d > 0) sb.Append(",\n");
                sb.Append("      "); JsonString(sb, r.Duplicates[d]);
            }
            sb.Append("\n    ]");
            if (r.InstantUTC != null) { Key("instantUTC"); JsonString(sb, r.InstantUTC); }
            Key("kept"); JsonString(sb, r.Kept);
            if (r.Latitude is { } la) { Key("latitude"); sb.Append(JsonNumber(la)); }
            if (r.LocalTime != null) { Key("localTime"); JsonString(sb, r.LocalTime); }
            if (r.Longitude is { } lo) { Key("longitude"); sb.Append(JsonNumber(lo)); }
            if (r.PlaceName != null) { Key("placeName"); JsonString(sb, r.PlaceName); }
            Key("placeSource"); JsonString(sb, r.PlaceSource);
            Key("recoverableBytes"); sb.Append(r.RecoverableBytes.ToString(CultureInfo.InvariantCulture));
            Key("timeSource"); JsonString(sb, r.TimeSource);
            if (r.UtcOffset != null) { Key("utcOffset"); JsonString(sb, r.UtcOffset); }
            Key("zoneSource"); JsonString(sb, r.ZoneSource);
            sb.Append("\n  }");
        }
        sb.Append("\n]");
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    /// A double as JSONEncoder writes it: Swift's description without a trailing ".0".
    private static string JsonNumber(double v)
    {
        var s = Fmt.Swift(v).Replace('E', 'e');
        return s.EndsWith(".0", StringComparison.Ordinal) ? s[..^2] : s;
    }

    private static void JsonString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
    }
}
