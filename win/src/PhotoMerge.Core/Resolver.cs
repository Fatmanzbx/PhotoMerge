using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace PhotoMerge;

/// Decides each photograph's capture time, timezone and place from what its files
/// claim, plus what the rest of the collection knows (PLAN §7.2, §7.3).
///
/// Order matters and is not arbitrary:
///   1. time   — a place cannot be inferred without knowing when
///   2. place  — from a measured fix, or the day's other fixes
///   3. zone   — from a MEASURED fix only; an inferred place may never certify one
///   4. re-anchor — a wall clock means nothing until its zone is known
public static class Resolver
{
    // MARK: inputs

    public sealed record Input
    {
        public int ClusterID { get; init; }
        public List<Claim> Claims { get; set; } = new();      // one per member file
    }

    public sealed record Claim
    {
        public string? CapturedAt { get; set; }       // "YYYY:MM:DD HH:MM:SS" as recorded
        public string? UtcOffset { get; set; }        // "+08:00" if the file says so
        public double? Lat { get; set; }
        public double? Lon { get; set; }
        public double Mtime { get; set; }             // filesystem, the weakest evidence there is
        public double? Ev { get; set; } = null;       // exposure value, for the daylight signal
        public string? FileName { get; set; } = null; // an epoch-ms name is an absolute instant
        public string? Model { get; set; } = null;    // device habit

        // Evidence from outside the image itself (BUILDLOG §2.1, INHERITED §2.7).
        /// An absolute instant: a video container's creation date, a Takeout
        /// sidecar's photoTakenTime, a Pixel or epoch filename. Never a wall clock.
        public double? UtcInstant { get; set; } = null;
        public string? UtcSource { get; set; } = null;
        /// A wall clock read from the filename — weaker than EXIF, far better than mtime.
        public string? NameLocal { get; set; } = null;
        public string? NameRule { get; set; } = null;
        /// GPS from a Takeout sidecar: the camera's fix, carried beside the file.
        public double? SidecarLat { get; set; } = null;
        public double? SidecarLon { get; set; } = null;
        /// The folder the file sits in, when it is not a Takeout wrapper.
        public string? Album { get; set; } = null;
    }

    /// Sources ranked by how directly they saw the capture.
    public static readonly Dictionary<string, int> UtcRank = new()
    {
        ["video container"] = 0, ["Takeout sidecar"] = 1,
        ["Pixel filename (UTC)"] = 2, ["epoch filename (UTC)"] = 3,
    };

    /// Evidence read off the files, as opposed to worked out from other photos.
    /// A time that is only a file's copy date, or nothing: it says when a file was
    /// copied, not when a photograph was taken, so nothing may be inferred from it —
    /// not the day's place, not a neighbour's zone (review finding 2).
    public static bool UnreliableTime(string s) => s == "none" || s.StartsWith("mtime", StringComparison.Ordinal);

    /// A zone a person set on one photograph, and which of its two readings to keep.
    public sealed record Fix
    {
        public string Offset { get; init; } = "";
        public bool KeepClock { get; set; } = false;
    }

    /// The centre of some fixes, on the sphere: an arithmetic mean of longitudes
    /// puts a day spent either side of 180° in the wrong hemisphere (review finding 31).
    public static (double, double) SphericalCentre(IReadOnlyList<(double, double)> pts)
    {
        double x = 0.0, y = 0.0, z = 0.0;
        foreach (var (la, lo) in pts)
        {
            double p = la * Math.PI / 180, l = lo * Math.PI / 180;
            x += Math.Cos(p) * Math.Cos(l); y += Math.Cos(p) * Math.Sin(l); z += Math.Sin(p);
        }
        var n = (double)pts.Count;
        return (Math.Atan2(z / n, Math.Sqrt((x / n) * (x / n) + (y / n) * (y / n))) * 180 / Math.PI,
                Math.Atan2(y / n, x / n) * 180 / Math.PI);
    }

    public static bool ReadZone(string s) =>
        s == "tag" || s.StartsWith("clock + ", StringComparison.Ordinal) || s == "you corrected it";
    public static bool ReadPlace(string s) => s == "measured" || s == "sidecar GPS";

    /// "YYYY:MM:DD HH:MM:SS" for an instant seen through an offset.
    public static string WallClock(double instant, double offset)
    {
        // Plain arithmetic rather than DateTime: no range to fall out of, and no
        // rounding of a fractional second — the calendar floors it, as Swift's does.
        var t = (long)Math.Floor(instant + offset);
        var days = t >= 0 ? t / 86400 : -((-t + 86399) / 86400);
        var sod = t - days * 86400;
        var (y, m, d) = Civil(days);
        return Fmt.F($"{y:0000}:{m:00}:{d:00} {sod / 3600:00}:{(sod % 3600) / 60:00}:{sod % 60:00}");
    }

    /// Days since 1970 → the civil date, in the Gregorian calendar.
    private static (long Y, long M, long D) Civil(long day)
    {
        var z = day + 719468;
        var era = (z >= 0 ? z : z - 146096) / 146097;
        var doe = z - era * 146097;
        var yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        var y0 = yoe + era * 400;
        var doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        var mp = (5 * doy + 2) / 153;
        var d = doy - (153 * mp + 2) / 5 + 1;
        var m = mp < 10 ? mp + 3 : mp - 9;
        var y = m <= 2 ? y0 + 1 : y0;
        return (y, m, d);
    }

    /// A wall clock and an instant of the same moment *are* its timezone. Rounded
    /// to the quarter hour; rejected if it is not a real offset.
    public static double? DerivedOffset(string local, double instant)
    {
        if (Epoch(local, "+00:00") is not { } asUTC) return null;
        var raw = asUTC - instant;
        var q = Math.Round(raw / 900, MidpointRounding.AwayFromZero) * 900;
        if (!(Math.Abs(raw - q) <= 120 && q >= -12 * 3600 && q <= 14 * 3600)) return null;
        return q;
    }

    /// A place a person gave: for a folder, a range of days, or both. Applied only to
    /// photographs nothing else could place (BUILDLOG §2.18, rule 4).
    public sealed record PlaceRule
    {
        public int Id { get; set; }
        public string? Folder { get; set; }
        public int? DayFrom { get; set; }
        public int? DayTo { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public string Label { get; set; } = "";

        public bool Matches(string? folder, int? day)
        {
            if (Folder != null && Folder != folder) return false;
            if (DayFrom is { } a && DayTo is { } b)
            {
                if (!(day is { } d && d >= a && d <= b)) return false;
            }
            return Folder != null || DayFrom != null;
        }
    }

    /// A day the resolver could not zone, with the ballot it would offer.
    public sealed record DayBallot
    {
        public int Day { get; set; }
        public string DateLabel { get; set; } = "";
        public int Photographs { get; set; }
        public Ballot.Result Ballot { get; set; } = new();
    }

    // MARK: outputs

    public sealed record Resolved
    {
        public int ClusterID { get; set; }
        public string? LocalTime { get; set; }        // capture-local, the thing a viewer sees
        public string TimeSource { get; set; } = "none";
        public string? UtcOffset { get; set; }
        public string ZoneSource { get; set; } = "none";
        public double? Lat { get; set; }
        public double? Lon { get; set; }
        public string PlaceSource { get; set; } = "none";
        /// Seconds since epoch, for ordering. Only meaningful once a zone is known.
        public double? Instant { get; set; }
    }

    public sealed record Stats
    {
        public int Dated { get; set; }
        public int Zoned { get; set; }
        public int Located { get; set; }
        public int TimeFromExif { get; set; }
        public int TimeFromMtime { get; set; }
        public int ZoneFromTag { get; set; }
        public int ZoneFromPlace { get; set; }
        public int ZoneFromNeighbour { get; set; }
        public int ZoneFromYou { get; set; }
        public int ZoneDerived { get; set; }
        public int TimeFromName { get; set; }
        public int TimeFromInstant { get; set; }
        public int ZoneCorrected { get; set; }
        public int TimeEntered { get; set; }
        public int PlaceEntered { get; set; }
        public int PlaceMeasured { get; set; }
        public int PlaceFromDay { get; set; }
        public int PlaceFromNeighbour { get; set; }
        public int PlaceFromFolder { get; set; }
        public int DeclinedFolderSpansTooFar { get; set; }
        public int PlaceFromRule { get; set; }
        public int BatchDowngraded { get; set; }
        public int DeclinedDaySpansTooFar { get; set; }
    }

    // MARK: tunables (all dials in the UI eventually)

    public static int EarliestPlausibleYear = 1990;

    /// The resolver's dials. A value, not globals, so the Dials pane can preview a
    /// setting on this collection without disturbing the stored result.
    /// (Codable in Swift: the JSON keys are the Swift names.)
    public sealed record Params
    {
        [JsonPropertyName("dayRadiusKM")]
        public double DayRadiusKM { get; set; } = 25.0;             // "same day, same place"
        [JsonPropertyName("travelMinutes")]
        public double TravelMinutes { get; set; } = 60.0;           // nearest-in-time bound
        [JsonPropertyName("batchThreshold")]
        public int BatchThreshold { get; set; } = 25;               // identical timestamps ⇒ batch artifact
    }

    public static double TravelKMH = 100.0;

    // MARK: time parsing

    /// Parses "YYYY:MM:DD HH:MM:SS" without a DateFormatter — this runs per file and
    /// DateFormatter is famously slow.
    public static (int Y, int Mo, int D, int H, int Mi, int Sec)? Parse(string? s)
    {
        if (s == null || s.Length < 19) return null;
        // Swift counts characters and then indexes UTF-8 bytes. For plain ASCII —
        // every real timestamp — both are the UTF-16 units; anything else takes
        // the slow road so the answer is still the same.
        var plain = true;
        foreach (var ch in s) { if (ch >= 0x80 || ch == '\r') { plain = false; break; } }
        if (plain)
        {
            int? Num(int a, int b)
            {
                var v = 0;
                for (var i = a; i < b; i++)
                {
                    if (!(s[i] >= 48 && s[i] <= 57)) return null;
                    v = v * 10 + (s[i] - 48);
                }
                return v;
            }
            if (Num(0, 4) is not { } y || Num(5, 7) is not { } mo || Num(8, 10) is not { } d
                || Num(11, 13) is not { } h || Num(14, 16) is not { } mi || Num(17, 19) is not { } sec)
                return null;
            return (y, mo, d, h, mi, sec);
        }
        else
        {
            if (new StringInfo(s).LengthInTextElements < 19) return null;
            var c = Encoding.UTF8.GetBytes(s);
            int? Num(int a, int b)
            {
                var v = 0;
                for (var i = a; i < b; i++)
                {
                    if (!(c[i] >= 48 && c[i] <= 57)) return null;
                    v = v * 10 + (c[i] - 48);
                }
                return v;
            }
            if (Num(0, 4) is not { } y || Num(5, 7) is not { } mo || Num(8, 10) is not { } d
                || Num(11, 13) is not { } h || Num(14, 16) is not { } mi || Num(17, 19) is not { } sec)
                return null;
            return (y, mo, d, h, mi, sec);
        }
    }

    public static bool Plausible(string? s)
    {
        if (Parse(s) is not { } p) return false;
        var year = DateTime.Now.Year;
        return p.Y >= EarliestPlausibleYear && p.Y <= year
            && p.Mo >= 1 && p.Mo <= 12 && p.D >= 1 && p.D <= 31;
    }

    /// Days since 1970 for a civil date — enough for "same day" and day ordering,
    /// and it avoids a timezone question we have not answered yet.
    public static int? DayNumber(string? s)
    {
        if (Parse(s) is not { } p) return null;
        int y = p.Y, m = p.Mo;
        if (m <= 2) { y -= 1; m += 12; }
        var era = (y >= 0 ? y : y - 399) / 400;
        var yoe = y - era * 400;
        var doy = (153 * (m - 3) + 2) / 5 + p.D - 1;
        var doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    public static int? SecondsOfDay(string? s)
    {
        if (Parse(s) is not { } p) return null;
        return p.H * 3600 + p.Mi * 60 + p.Sec;
    }

    /// Local wall clock → epoch seconds. **Requires** an offset: treating an unknown
    /// zone as UTC invents an instant nobody chose, which is how a wall clock ends up
    /// silently six hours wrong (INHERITED §2.8). No zone, no instant — the photo
    /// still sorts correctly within its own day by local time.
    public static double? Epoch(string? local, string? offset)
    {
        if (offset == null) return null;
        if (DayNumber(local) is not { } day || SecondsOfDay(local) is not { } sod) return null;
        return (double)day * 86400 + (double)sod - OffsetSeconds(offset);
    }

    public static double OffsetSeconds(string? o)
    {
        if (o == null || o.Length < 6) return 0;
        var sign = o.StartsWith("-", StringComparison.Ordinal) ? -1.0 : 1.0;
        var parts = o[1..].Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (Number(parts.Length > 0 ? parts[0] : "0") is not { } h) return 0;
        var m = parts.Length > 1 ? (Number(parts[1]) ?? 0) : 0;
        return sign * (h * 3600 + m * 60);
    }

    /// Swift's `Double(text)`: the whole text or nothing, and no surrounding spaces.
    private static double? Number(string s)
    {
        if (s.Length == 0) return null;
        foreach (var ch in s) if (char.IsWhiteSpace(ch)) return null;
        return Fmt.ParseDouble(s);
    }

    public static string OffsetString(double seconds)
    {
        var s = (int)Math.Round(seconds, MidpointRounding.AwayFromZero);
        var sign = s < 0 ? "-" : "+";
        var a = Math.Abs(s);
        return sign + Fmt.F($"{a / 3600:00}:{(a % 3600) / 60:00}");
    }

    // MARK: geography

    public static double HaversineKM(double aLat, double aLon, double bLat, double bLon)
    {
        double r = 6371.0, p = Math.PI / 180;
        double dLat = (bLat - aLat) * p, dLon = (bLon - aLon) * p;
        var s = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
              + Math.Cos(aLat * p) * Math.Cos(bLat * p) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var q = Math.Sqrt(s);
        return 2 * r * Math.Asin(q < 1 ? q : 1);
    }

    // MARK: the pass

    private static readonly string[] months = { "", "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

    /// A day number back to a readable date.
    public static string DayLabel(int day)
    {
        var z = day + 719468;
        var era = (z >= 0 ? z : z - 146096) / 146097;
        var doe = z - era * 146097;
        var yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        var y0 = yoe + era * 400;
        var doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        var mp = (5 * doy + 2) / 153;
        var d = doy - (153 * mp + 2) / 5 + 1;
        var m = mp < 10 ? mp + 3 : mp - 9;
        var y = m <= 2 ? y0 + 1 : y0;
        if (Lang.Chinese) return $"{y}年{m}月{d}日";
        return $"{d} {months[Math.Max(1, Math.Min(12, m))]} {y}";
    }

    private readonly record struct Obs(double Lat, double Lon, int Month, double Offset);

    /// `TimeZone.current.secondsFromGMT(for:)`.
    private static double LocalOffset(double instant)
    {
        try { return Math.Truncate(TimeZoneInfo.Local.GetUtcOffset(Clock.Utc(instant)).TotalSeconds); }
        catch { return 0; }
    }

    /// `picks` maps a day number to an offset the *user* chose from a ballot. A
    /// choice is the strongest evidence in the system — stronger than a tag, which
    /// can be wrong — so it is applied before any inference and then allowed to
    /// propagate to neighbouring days like any other known zone.
    /// `fixes` maps a cluster to an offset a person corrected it to. The instant is
    /// kept and the wall clock follows: the file's clock was right about *when*,
    /// wrong about *where on the globe that was* (Audit).
    public static (List<Resolved> Out, Stats Stats) Resolve(
        IReadOnlyList<Input> inputs, IReadOnlyDictionary<int, string>? picks = null,
        Params? @params = null, IReadOnlyDictionary<int, Fix>? fixes = null,
        IReadOnlyList<PlaceRule>? rules = null,
        IReadOnlyDictionary<int, Manual.Entry>? manual = null)
    {
        picks ??= new Dictionary<int, string>();
        @params ??= new Params();
        fixes ??= new Dictionary<int, Fix>();
        rules ??= new List<PlaceRule>();
        manual ??= new Dictionary<int, Manual.Entry>();

        var stats = new Stats();
        var @out = new List<Resolved>(inputs.Count);

        // ---- batch detection: a timestamp shared by very many files is an export
        // artifact, not a capture time (INHERITED §2.5).
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var i in inputs)
            foreach (var c in i.Claims)
                if (c.CapturedAt is { } t) seen[t] = seen.GetValueOrDefault(t) + 1;
        var batched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in seen) if (kv.Value >= @params.BatchThreshold) batched.Add(kv.Key);

        // ---- 1. time: earliest plausible EXIF claim wins (INHERITED §2.6); then a
        // filename's wall clock; then an absolute instant; the file date last.
        var utcOnly = new HashSet<int>();                        // indices awaiting a zone
        var pendingUTC = new Dictionary<int, (double U, string Src)>();
        foreach (var input in inputs)
        {
            var r = new Resolved { ClusterID = input.ClusterID };
            string? best = null;
            string? bestOffset = null;
            foreach (var c in input.Claims)
            {
                if (!Plausible(c.CapturedAt) || c.CapturedAt is not { } t) continue;
                if (batched.Contains(t)) { stats.BatchDowngraded += 1; continue; }
                if (best == null || string.CompareOrdinal(t, best) < 0) { best = t; bestOffset = c.UtcOffset; }
                // the same clock on another copy, which also says its offset: take it,
                // whichever copy was read first (audit R3)
                else if (t == best && bestOffset == null && c.UtcOffset != null) bestOffset = c.UtcOffset;
            }
            // the most direct absolute instant any copy carries
            (double U, string Src)? instant = null;
            foreach (var c in input.Claims)
            {
                if (c.UtcInstant is not { } u || c.UtcSource is not { } s || !(u > 631_152_000)) continue;
                if (instant is not { } cur) { instant = (u, s); continue; }
                int ra = UtcRank.GetValueOrDefault(s, 9), rb = UtcRank.GetValueOrDefault(cur.Src, 9);
                if (ra < rb || (ra == rb && u < cur.U)) instant = (u, s);
            }
            Claim? named = null;
            foreach (var c in input.Claims) if (Plausible(c.NameLocal)) { named = c; break; }

            if (best != null)
            {
                r.LocalTime = best;
                r.TimeSource = "exif";
                stats.TimeFromExif += 1;
                if (bestOffset != null) { r.UtcOffset = bestOffset; r.ZoneSource = "tag"; stats.ZoneFromTag += 1; }
            }
            else if (named != null && named.NameLocal != null)
            {
                r.LocalTime = named.NameLocal;
                r.TimeSource = named.NameRule ?? "filename";
                stats.TimeFromName += 1;
            }
            else if (instant is { } inst)
            {
                r.Instant = inst.U;
                r.TimeSource = inst.Src;
                stats.TimeFromInstant += 1;
                pendingUTC[@out.Count] = (inst.U, inst.Src);
            }
            else
            {
                double? m = null;
                foreach (var c in input.Claims)
                    if (c.Mtime > 0 && (m == null || c.Mtime < m.Value)) m = c.Mtime;
                if (m is { } mt)
                {
                    // last resort, and marked as such so the UI can say so
                    r.LocalTime = WallClock(mt, offset: LocalOffset(mt));
                    r.TimeSource = "mtime (unreliable)";
                    stats.TimeFromMtime += 1;
                }
            }
            // A wall clock and an instant of the same moment give the zone exactly.
            // Not from a date-only filename: midnight is not when it was taken.
            if (r.UtcOffset == null && r.LocalTime != null && instant is { } both
                && !r.TimeSource.StartsWith("mtime", StringComparison.Ordinal)
                && !r.TimeSource.Contains("date only", StringComparison.Ordinal)
                && DerivedOffset(local: r.LocalTime, instant: both.U) is { } derived)
            {
                r.UtcOffset = OffsetString(derived);
                r.ZoneSource = $"clock + {both.Src} instant";
                stats.ZoneDerived += 1;
            }
            // a measured fix on any member is the strongest place evidence
            foreach (var c in input.Claims)
            {
                if (c.Lat == null) continue;
                r.Lat = c.Lat; r.Lon = c.Lon;
                r.PlaceSource = "measured";
                break;
            }
            if (r.Lat == null)
            {
                foreach (var c in input.Claims)
                {
                    if (c.SidecarLat == null) continue;
                    r.Lat = c.SidecarLat; r.Lon = c.SidecarLon;
                    r.PlaceSource = "sidecar GPS";
                    break;
                }
            }
            if (r.Lat != null) stats.PlaceMeasured += 1;
            @out.Add(r);
        }

        // ---- 1-entered. a day you typed replaces only a missing date, a file-date
        // guess or a date-only name — never a date the file records.
        if (manual.Count > 0)
        {
            for (var i = 0; i < @out.Count; i++)
            {
                if (!manual.TryGetValue(@out[i].ClusterID, out var entry) || entry.Day is not { } d) continue;
                var ts = @out[i].TimeSource;
                if (!(ts == "none" || ts.StartsWith("mtime", StringComparison.Ordinal)
                      || ts.Contains("date only", StringComparison.Ordinal))) continue;
                @out[i].LocalTime = d + " " + Manual.DayTime;
                @out[i].TimeSource = "you entered the day";
                @out[i].Instant = null;
                pendingUTC.Remove(i);
                stats.TimeEntered += 1;
            }
        }

        // ---- 1a. an instant with no wall clock needs a zone before it has a day.
        // Only read-quality evidence is used, and a zone is never invented: with
        // none, the time is shown in UTC and said to be.
        if (pendingUTC.Count > 0)
        {
            var obs = new List<Obs>();
            var knownT = new List<(double T, double Off)>();
            foreach (var r in @out)
            {
                if (!ReadZone(r.ZoneSource)) continue;
                if (r.UtcOffset is not { } o || Parse(r.LocalTime) is not { } p) continue;
                var off = OffsetSeconds(o);
                if (r.Lat is { } la && r.Lon is { } lo && ReadPlace(r.PlaceSource))
                    obs.Add(new Obs(la, lo, p.Mo, off));
                if (Epoch(r.LocalTime, o) is { } t) knownT.Add((t, off));
            }
            knownT = knownT.OrderBy(k => k.T).ToList();
            // Each pending instant is settled on its own; the order is only fixed
            // so that a run is repeatable.
            foreach (var i in pendingUTC.Keys.OrderBy(k => k).ToList())
            {
                var pend = pendingUTC[i];
                var month = Parse(WallClock(pend.U, offset: 0))?.Mo ?? 0;
                double? off = null;
                if (@out[i].Lat is { } la && @out[i].Lon is { } lo)
                {
                    (double D, double Off)? best = null;
                    foreach (var o in obs)
                    {
                        var d = HaversineKM(la, lo, o.Lat, o.Lon) + (o.Month == month ? 0 : 50);
                        if (best == null || d < best.Value.D) best = (d, o.Offset);
                    }
                    if (best is { } b && b.D < 300)
                    {
                        off = b.Off; @out[i].ZoneSource = "from a nearby photo's own offset";
                    }
                }
                if (off == null && knownT.Count > 0)
                {
                    // nearest instant, by binary search
                    int low = 0, high = knownT.Count - 1;
                    while (low < high) { var m = (low + high) / 2; if (knownT[m].T < pend.U) low = m + 1; else high = m; }
                    int? k = null;
                    foreach (var cand in new[] { low - 1, low })
                    {
                        if (!(cand >= 0 && cand < knownT.Count)) continue;
                        if (k == null || Math.Abs(knownT[cand].T - pend.U) < Math.Abs(knownT[k.Value].T - pend.U)) k = cand;
                    }
                    if (k is { } kk && Math.Abs(knownT[kk].T - pend.U) <= 48 * 3600)
                    {
                        off = knownT[kk].Off; @out[i].ZoneSource = "nearest photo in time";
                    }
                }
                if (off is { } found)
                {
                    @out[i].UtcOffset = OffsetString(found);
                    @out[i].LocalTime = WallClock(pend.U, offset: found);
                }
                else
                {
                    @out[i].LocalTime = WallClock(pend.U, offset: 0);
                    @out[i].TimeSource = pend.Src + ", shown in UTC";
                    utcOnly.Add(i);
                }
            }
        }

        // ---- 1c. what you corrected: the right offset, keeping either the instant
        // (the default: the moment was right, the clock shown was not) or the clock
        // (the camera showed local time; only the stamped zone was wrong).
        if (fixes.Count > 0)
        {
            for (var i = 0; i < @out.Count; i++)
            {
                if (!fixes.TryGetValue(@out[i].ClusterID, out var fx)) continue;
                var o = fx.Offset;
                if (fx.KeepClock)
                {
                    if (@out[i].LocalTime != null) @out[i].Instant = Epoch(@out[i].LocalTime, o);
                }
                else
                {
                    var instant = @out[i].Instant ?? Epoch(@out[i].LocalTime, @out[i].UtcOffset);
                    if (instant is { } at)
                    {
                        @out[i].LocalTime = WallClock(at, offset: OffsetSeconds(o));
                        @out[i].Instant = at;
                    }
                }
                utcOnly.Remove(i);
                const string shown = ", shown in UTC";
                if (@out[i].TimeSource.EndsWith(shown, StringComparison.Ordinal))
                    @out[i].TimeSource = @out[i].TimeSource[..^shown.Length];
                @out[i].UtcOffset = o;
                @out[i].ZoneSource = "you corrected it";
                stats.ZoneCorrected += 1;
            }
        }

        // ---- 1b. what you chose, before anything is inferred
        if (picks.Count > 0)
        {
            // A pick fills a gap; it never overrides an offset the file itself
            // carries. Ballots are only ever offered for gaps, so this is belt and
            // braces against a stale pick after the collection changes.
            for (var i = 0; i < @out.Count; i++)
            {
                if (!(@out[i].ZoneSource == "none" && !utcOnly.Contains(i))) continue;
                if (DayNumber(@out[i].LocalTime) is not { } d || !picks.TryGetValue(d, out var o)) continue;
                @out[i].UtcOffset = o;
                @out[i].ZoneSource = "you chose it";
                stats.ZoneFromYou += 1;
            }
        }

        // ---- 2. place: same day, same place; then nearest in time, travel-bounded
        var fixesByDay = new Dictionary<int, List<(int Sod, double Lat, double Lon)>>();
        for (var idx = 0; idx < @out.Count; idx++)
        {
            var r = @out[idx];
            if (!(ReadPlace(r.PlaceSource) && !utcOnly.Contains(idx))) continue;
            if (DayNumber(r.LocalTime) is not { } d || SecondsOfDay(r.LocalTime) is not { } s
                || r.Lat is not { } la || r.Lon is not { } lo) continue;
            if (!fixesByDay.TryGetValue(d, out var list)) fixesByDay[d] = list = new();
            list.Add((s, la, lo));
        }
        // a day whose fixes cluster tightly was spent in one place
        var dayCentre = new Dictionary<int, (double, double)>();
        foreach (var (day, dayFixes) in fixesByDay)
        {
            if (!(dayFixes.Count > 0)) continue;
            var (la, lo) = SphericalCentre(dayFixes.Select(f => (f.Lat, f.Lon)).ToList());
            var spread = 0.0;
            var first = true;
            foreach (var f in dayFixes)
            {
                var km = HaversineKM(f.Lat, f.Lon, la, lo);
                if (first || spread < km) spread = km;
                first = false;
            }
            if (spread <= @params.DayRadiusKM) dayCentre[day] = (la, lo);
        }
        for (var i = 0; i < @out.Count; i++)
        {
            if (!(@out[i].PlaceSource == "none" && !utcOnly.Contains(i) && !UnreliableTime(@out[i].TimeSource))) continue;
            if (DayNumber(@out[i].LocalTime) is not { } day) continue;
            if (dayCentre.TryGetValue(day, out var c))
            {
                @out[i].Lat = c.Item1; @out[i].Lon = c.Item2;
                @out[i].PlaceSource = "same day, same place";
                stats.PlaceFromDay += 1;
            }
            else if (fixesByDay.TryGetValue(day, out var dayFixes) && SecondsOfDay(@out[i].LocalTime) is { } sod)
            {
                // travel bound: how far could the photographer have got?
                (int Sod, double Lat, double Lon)? near = null;
                foreach (var f in dayFixes)
                    if (near == null || Math.Abs(f.Sod - sod) < Math.Abs(near.Value.Sod - sod)) near = f;
                if (near is { } n)
                {
                    var minutes = (double)Math.Abs(n.Sod - sod) / 60;
                    if (minutes <= @params.TravelMinutes)
                    {
                        @out[i].Lat = n.Lat; @out[i].Lon = n.Lon;
                        @out[i].PlaceSource = $"nearest fix, {(int)minutes} min";
                        stats.PlaceFromNeighbour += 1;
                    }
                    else { stats.DeclinedDaySpansTooFar += 1; }
                }
            }
            else if (fixesByDay.ContainsKey(day))
            {
                stats.DeclinedDaySpansTooFar += 1;
            }
        }

        // ---- 2b. same folder, same place (BUILDLOG §2.18). A folder is usually a
        // trip, not a place — one named for a country held three weeks and 2,000 km — so it
        // names a place only when the photographs in it that DO carry a fix are
        // all close together. The same radius as "same day": no new threshold.
        // (Kept in index order: Swift walks a dictionary here, in no order at all.)
        var albumOf = new SortedDictionary<int, string>();
        for (var i = 0; i < inputs.Count; i++)
        {
            foreach (var c in inputs[i].Claims)
                if (c.Album is { } a) { albumOf[i] = a; break; }
        }
        if (albumOf.Count > 0)
        {
            var albumFixes = new Dictionary<string, List<(double, double)>>(StringComparer.Ordinal);
            foreach (var (i, a) in albumOf)
            {
                if (!ReadPlace(@out[i].PlaceSource)) continue;
                if (@out[i].Lat is { } la && @out[i].Lon is { } lo)
                {
                    if (!albumFixes.TryGetValue(a, out var list)) albumFixes[a] = list = new();
                    list.Add((la, lo));
                }
            }
            var centre = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
            foreach (var (a, fx) in albumFixes)
            {
                if (!(fx.Count >= 3)) continue;
                var (la, lo) = SphericalCentre(fx);
                var spread = 0.0;
                var first = true;
                foreach (var f in fx)
                {
                    var km = HaversineKM(f.Item1, f.Item2, la, lo);
                    if (first || spread < km) spread = km;
                    first = false;
                }
                if (spread <= @params.DayRadiusKM) centre[a] = (la, lo); else stats.DeclinedFolderSpansTooFar += 1;
            }
            foreach (var (i, a) in albumOf)
            {
                if (!(@out[i].PlaceSource == "none" && !utcOnly.Contains(i))) continue;
                if (!centre.TryGetValue(a, out var c)) continue;
                @out[i].Lat = c.Item1; @out[i].Lon = c.Item2;
                @out[i].PlaceSource = "same folder, same place";
                stats.PlaceFromFolder += 1;
            }
        }

        // ---- 2c. your place rules, last of all: a folder rule before a date rule,
        // the narrower range first, so the most specific thing you said wins.
        if (rules.Count > 0)
        {
            var ordered = rules
                .OrderBy(x => x.Folder == null ? 1 : 0)
                .ThenBy(x => unchecked((long)(x.DayTo ?? long.MaxValue) - (long)(x.DayFrom ?? 0)))
                .ToList();
            for (var i = 0; i < @out.Count; i++)
            {
                if (!(@out[i].PlaceSource == "none" && !utcOnly.Contains(i))) continue;
                // a copy date matches no range: only a folder rule may place such a file
                var day = UnreliableTime(@out[i].TimeSource) ? null : DayNumber(@out[i].LocalTime);
                var album = albumOf.TryGetValue(i, out var a) ? a : null;
                PlaceRule? rule = null;
                foreach (var x in ordered)
                    if ((x.Folder != null || day != null) && x.Matches(folder: album, day: day)) { rule = x; break; }
                if (rule == null) continue;
                @out[i].Lat = rule.Lat; @out[i].Lon = rule.Lon;
                @out[i].PlaceSource = "your rule: " + rule.Label;
                stats.PlaceFromRule += 1;
            }
        }

        // ---- 2d. a place you typed replaces a missing or worked-out one — never a
        // place the file or its sidecar records.
        if (manual.Count > 0)
        {
            for (var i = 0; i < @out.Count; i++)
            {
                if (ReadPlace(@out[i].PlaceSource)) continue;
                if (!manual.TryGetValue(@out[i].ClusterID, out var e) || e.Lat is not { } la || e.Lon is not { } lo) continue;
                @out[i].Lat = la; @out[i].Lon = lo;
                @out[i].PlaceSource = e.Confirmed ? "you confirmed it" : "you entered it";
                stats.PlaceEntered += 1;
            }
        }

        // ---- 3. zone from place — MEASURED fixes only (INHERITED §2.16).
        // No offline coordinate→timezone API exists on macOS and a shapefile is a
        // 50 MB dependency, so learn the mapping from this collection: every photo
        // that carries BOTH a measured fix and its own offset is an observation.
        var observations = new List<Obs>();
        foreach (var r in @out)
        {
            if (!(ReadPlace(r.PlaceSource) && ReadZone(r.ZoneSource))) continue;
            if (r.Lat is not { } la || r.Lon is not { } lo || Parse(r.LocalTime) is not { } p
                || r.UtcOffset is not { } o) continue;
            observations.Add(new Obs(la, lo, p.Mo, OffsetSeconds(o)));
        }
        for (var i = 0; i < @out.Count; i++)
        {
            if (!(@out[i].ZoneSource == "none" && !utcOnly.Contains(i))) continue;
            // a place you entered may look up its zone, though it never teaches one
            if (!(ReadPlace(@out[i].PlaceSource) || @out[i].PlaceSource == "you entered it" || @out[i].PlaceSource == "you confirmed it")
                || @out[i].Lat is not { } la || @out[i].Lon is not { } lo
                || Parse(@out[i].LocalTime) is not { } p) continue;
            // nearest observation, preferring the same month so DST matches
            (double D, double Off)? best = null;
            foreach (var ob in observations)
            {
                var d = HaversineKM(la, lo, ob.Lat, ob.Lon)
                    + (ob.Month == p.Mo ? 0 : 50);     // mild penalty for a different season
                if (best == null || d < best.Value.D) best = (d, ob.Offset);
            }
            if (best is { } b && b.D < 300)               // within ~300 km of a known offset
            {
                @out[i].UtcOffset = OffsetString(b.Off);
                @out[i].ZoneSource = "from a nearby photo's own offset";
                stats.ZoneFromPlace += 1;
            }
        }

        // ---- 4. zone from the nearest dated neighbour, for what is still unknown
        var known = new List<(int Idx, int Day, string Off)>();
        for (var idx = 0; idx < @out.Count; idx++)
        {
            var r = @out[idx];
            if (!(r.ZoneSource != "none" && r.LocalTime != null)) continue;
            if (DayNumber(r.LocalTime) is not { } d || r.UtcOffset is not { } o) continue;
            known.Add((idx, d, o));
        }
        known = known.OrderBy(k => k.Day).ToList();
        if (known.Count > 0)
        {
            for (var i = 0; i < @out.Count; i++)
            {
                if (!(@out[i].ZoneSource == "none" && !utcOnly.Contains(i) && !UnreliableTime(@out[i].TimeSource))) continue;
                if (DayNumber(@out[i].LocalTime) is not { } d) continue;
                (int Gap, string Off)? best = null;
                foreach (var k in known)
                {
                    var gap = Math.Abs(k.Day - d);
                    if (best == null || gap < best.Value.Gap) best = (gap, k.Off);
                    if (gap == 0) break;
                }
                if (best is { } b && b.Gap <= 2)          // within two days
                {
                    @out[i].UtcOffset = b.Off;
                    @out[i].ZoneSource = "nearest dated photo";
                    stats.ZoneFromNeighbour += 1;
                }
            }
        }

        // ---- 5. re-anchor: a wall clock is only an instant once its zone is known
        for (var i = 0; i < @out.Count; i++)
        {
            // an instant read as an instant stands; otherwise one exists only with a zone
            if (@out[i].Instant == null) @out[i].Instant = Epoch(@out[i].LocalTime, @out[i].UtcOffset);
            if (@out[i].LocalTime != null) stats.Dated += 1;
            if (@out[i].UtcOffset != null) stats.Zoned += 1;
            if (@out[i].Lat != null) stats.Located += 1;
        }
        return (@out, stats);
    }

    /// Everything a ballot needs, grouped by day and computed once. Built so the
    /// same code path can be used to *back-test* the ballot: hide a day whose zone
    /// is known, re-derive it, and see whether the ballot agrees (PLAN §11, M6).
    public sealed record DayIndex
    {
        public Dictionary<int, double> OffsetByDay { get; set; } = new();
        public Dictionary<string, Dictionary<int, double>> OffsetByModelDay { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<int, (double Lon, bool Measured)> LonByDay { get; set; } = new();
        public Dictionary<int, List<Ballot.Photo>> PhotosByDay { get; set; } = new();
        public Dictionary<int, string> ModelByDay { get; set; } = new();
        public HashSet<int> UnzonedDays { get; set; } = new();
        /// Days whose date was read off the photograph, not off the filesystem.
        public HashSet<int> RealDays { get; set; } = new();
    }

    public static DayIndex Index(IReadOnlyList<Input> inputs, IReadOnlyList<Resolved> resolved)
    {
        var byID = new Dictionary<int, Input>();
        foreach (var i in inputs) byID[i.ClusterID] = i;

        var ix = new DayIndex();
        // Sorted, because several of these maps keep one value per day and the
        // caller's array order is a dictionary's iteration order.
        foreach (var r in resolved.OrderBy(x => x.ClusterID))
        {
            if (DayNumber(r.LocalTime) is not { } day) continue;
            if (r.TimeSource == "exif") ix.RealDays.Add(day);
            if (r.UtcOffset is { } o) ix.OffsetByDay[day] = OffsetSeconds(o);
            else if (r.TimeSource == "exif") ix.UnzonedDays.Add(day);
            if (r.Lon is { } lo) ix.LonByDay[day] = (lo, r.PlaceSource == "measured");

            var c = byID.TryGetValue(r.ClusterID, out var input) && input.Claims.Count > 0 ? input.Claims[0] : null;
            if (c?.Model is { } model)
            {
                ix.ModelByDay[day] = model;
                if (r.UtcOffset is { } mo)
                {
                    if (!ix.OffsetByModelDay.TryGetValue(model, out var hist)) ix.OffsetByModelDay[model] = hist = new();
                    hist[day] = OffsetSeconds(mo);
                }
            }
            if (SecondsOfDay(r.LocalTime) is { } sod)
            {
                if (!ix.PhotosByDay.TryGetValue(day, out var photos)) ix.PhotosByDay[day] = photos = new();
                photos.Add(new Ballot.Photo
                {
                    SecondsOfDay = sod, Ev = c?.Ev,
                    EpochMillisName = c?.FileName is { } fn ? Ballot.EpochMillisFromName(fn) : null,
                });
            }
        }
        return ix;
    }

    /// The commonest value; of equally common ones, the smallest — so the answer
    /// does not depend on the order a dictionary happens to be walked in.
    private static (double Key, int Value)? Commonest(Dictionary<double, int> tally)
    {
        (double Key, int Value)? best = null;
        foreach (var kv in tally)
        {
            if (best is not { } b || kv.Value > b.Value || (kv.Value == b.Value && kv.Key < b.Key))
                best = (kv.Key, kv.Value);
        }
        return best;
    }

    /// The context for one day. `hiding` removes days from the evidence — pass the
    /// day itself to ask what the ballot would say if its zone were unknown.
    public static Ballot.Context? Context(int day, DayIndex ix, IReadOnlySet<int>? hiding = null)
    {
        hiding ??= new HashSet<int>();
        if (!ix.PhotosByDay.TryGetValue(day, out var photos) || photos.Count == 0) return null;

        // Nearest day with a zone. Equidistant days are common — one either side —
        // so the tie is broken by majority offset and then by the earlier day, or
        // the same collection would score differently on every run.
        (double Off, int Gap)? nearest = null;
        var minGap = int.MaxValue;
        foreach (var d in ix.OffsetByDay.Keys)
            if (!hiding.Contains(d)) minGap = Math.Min(minGap, Math.Abs(d - day));
        if (minGap != int.MaxValue)
        {
            var tally = new Dictionary<double, int>();
            foreach (var (d, o) in ix.OffsetByDay)
                if (!hiding.Contains(d) && Math.Abs(d - day) == minGap) tally[o] = tally.GetValueOrDefault(o) + 1;
            if (Commonest(tally) is { } best) nearest = (best.Key, minGap);
        }
        double? deviceOffset = null;
        var deviceSamples = 0;
        if (ix.ModelByDay.TryGetValue(day, out var model) && ix.OffsetByModelDay.TryGetValue(model, out var hist))
        {
            var tally = new Dictionary<double, int>();
            foreach (var (d, o) in hist)
                if (Math.Abs(d - day) <= 14 && !hiding.Contains(d)) tally[o] = tally.GetValueOrDefault(o) + 1;
            if (Commonest(tally) is { } best) { deviceOffset = best.Key; deviceSamples = best.Value; }
        }
        (double Lon, bool Measured)? lon = ix.LonByDay.TryGetValue(day, out var l) ? l : null;
        return new Ballot.Context
        {
            Day = day, Photos = new List<Ballot.Photo>(photos),
            Longitude = lon?.Lon, LongitudeIsMeasured = lon?.Measured ?? false,
            NeighbourOffset = nearest?.Off, NeighbourGapDays = nearest?.Gap ?? 999,
            DeviceOffset = deviceOffset, DeviceSamples = deviceSamples,
        };
    }

    /// Ballots for whatever is still unzoned, grouped by day (PLAN §7.4).
    /// Proposals only — nothing here is applied.
    ///
    /// Only days whose *date* came off the photograph are offered: a day assembled
    /// from filesystem timestamps is not a day the person was anywhere, so asking
    /// them to zone it is a nonsense question.
    public static List<DayBallot> Ballots(IReadOnlyList<Input> inputs, IReadOnlyList<Resolved> resolved)
    {
        var ix = Index(inputs, resolved);
        var counts = new Dictionary<int, int>();
        foreach (var r in resolved)
        {
            if (!(r.UtcOffset == null && r.TimeSource == "exif") || DayNumber(r.LocalTime) is not { } d) continue;
            counts[d] = counts.GetValueOrDefault(d) + 1;
        }
        var @out = new List<DayBallot>();
        // Earliest day first, and a stable sort after it: Swift walks a set here,
        // so days with the same number of photographs come out in no fixed order.
        foreach (var day in ix.UnzonedDays.OrderBy(d => d))
        {
            if (Context(day, ix) is not { } ctx) continue;
            var b = Ballot.Rank(ctx);
            if (b.Ranked.Count == 0) continue;
            @out.Add(new DayBallot
            {
                Day = day, DateLabel = DayLabel(day),
                Photographs = counts.GetValueOrDefault(day), Ballot = b,
            });
        }
        return @out.OrderByDescending(x => x.Photographs).ToList();
    }
}
