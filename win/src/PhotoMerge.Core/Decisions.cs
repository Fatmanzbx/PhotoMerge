namespace PhotoMerge;

/// "Why is this here?" — the full chain for any asset (PLAN §5, M7).
///
/// Every sentence is generated from what the catalog stores, by a pure function, so
/// it can be tested and cannot drift from what the resolver actually did. The rule
/// the whole app rests on applies here too: say where each fact came from, and say
/// plainly when it was worked out rather than read.
public static class Decisions
{
    public sealed record FileClaim
    {
        public int Id { get; init; }
        public string Path { get; init; } = "";
        public string Role { get; init; } = "";
        public string? Reason { get; init; }
        public string? CapturedAt { get; init; }
        public string? UtcOffset { get; init; }
        public double? Lat { get; init; }
        public double? Lon { get; init; }
        public string? Model { get; init; }
        public long Bytes { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public double? UtcInstant { get; set; } = null;
        public string? UtcSource { get; set; } = null;
        public string? NameClock { get; set; } = null;
        public string? NameRule { get; set; } = null;
        public string? Sidecar { get; set; } = null;
        public string? Album { get; set; } = null;
        public string Name => Paths.FileName(Path);
    }

    public sealed record Asset
    {
        public int ClusterID { get; init; }
        public string Method { get; init; } = "";
        public System.Collections.Generic.List<FileClaim> Files { get; init; } = new();
        public Resolver.Resolved? Resolution { get; init; }
        public FileClaim? Canonical => Files.FirstOrDefault(f => f.Role == "canonical") ?? Files.FirstOrDefault();
    }

    public enum Provenance { Read, Inferred, Chosen, Unknown }

    public sealed record Step
    {
        public string Topic { get; init; } = "";
        public string Answer { get; init; } = "";
        public string Why { get; init; } = "";
        public Provenance Provenance { get; init; }
        public string Id => Topic;
    }

    private static Step Make(string topic, string answer, string why, Provenance provenance) =>
        new Step { Topic = topic, Answer = answer, Why = why, Provenance = provenance };

    // MARK: explanation

    public static System.Collections.Generic.List<Step> Explain(Asset a, Resolver.Params? @params = null)
    {
        var p = @params ?? new Resolver.Params();
        return new() { Identity(a), Time(a), Zone(a), Place(a, p) };
    }

    public static Step Identity(Asset a)
    {
        var step = IdentityOfCopies(a);
        if (a.Files.FirstOrDefault(f => f.Role == "companion") is { } clip)
        {
            step = Make(step.Topic,
                        step.Answer == L("One file") ? L("A Live Photo") : L($"{step.Answer}, live"),
                        step.Why + L($" Its motion is {clip.Name}, {Ldyn(clip.Reason?.Split(" — ").Last() ?? "paired")} — the still and its clip are one photograph."),
                        step.Provenance);
        }
        return step;
    }

    public static Step IdentityOfCopies(Asset a)
    {
        var n = a.Files.Count(f => f.Role != "companion");
        var kept = a.Canonical is { } k ? L($"Kept {k.Name} — {Ldyn(k.Reason?.Replace("kept: ", "") ?? "the best copy")}.") : "";
        if (n == 1)
            return Make(L("Identity"), L("One file"),
                        L("Nothing else in your sources matched it."), Provenance.Read);
        switch (a.Method)
        {
            case "exact":
                return Make(L("Identity"), L($"{n} identical files"),
                            L($"Every copy is byte-for-byte the same file. {kept}"), Provenance.Read);
            case "same image":
                return Make(L("Identity"), L($"{n} copies, same pixels"),
                            L($"The files differ, but decode to the same image — a re-save or a metadata edit. {kept}"),
                            Provenance.Read);
            case "chosen":
                return Make(L("Identity"), L($"{n} copies of one photograph"),
                            L($"You looked at these and said they are the same photograph. {kept}"),
                            Provenance.Chosen);
            case "same recording":
                return Make(L("Identity"), L($"{n} copies of one recording"),
                            L($"Same duration, and frames sampled at 10%, 50% and 90% match. {kept}"),
                            Provenance.Inferred);
            default:
                return Make(L("Identity"), L($"{n} copies of one photograph"),
                            L($"Their perceptual fingerprints are near-identical, they share a capture instant, and a pixel comparison at two resolutions agrees — so this is a re-encode, not a similar shot. {kept}"),
                            Provenance.Inferred);
        }
    }

    public static Step Time(Asset a)
    {
        if (a.Resolution is not { } r || r.LocalTime is not { } t)
        {
            return Make(L("When"), L("Unknown"),
                        L("No copy carries a capture date, and none has a usable file date."),
                        Provenance.Unknown);
        }
        if (r.TimeSource.EndsWith(", shown in UTC", StringComparison.Ordinal))
        {
            var src = r.TimeSource.Replace(", shown in UTC", "");
            return Make(L("When"), Pretty(t) + " UTC",
                        L($"The {Ldyn(src).ToLowerInvariant()} records the exact instant, but nothing says which timezone it was taken in — so it is shown in UTC rather than given a zone that might be wrong. Its order against every other photograph is still exact."),
                        Provenance.Read);
        }
        switch (r.TimeSource)
        {
            case "you entered the day":
                return Make(L("When"), PrettyDay(t),
                            L("No copy carries a capture date. You entered this day in Fill in; the time of day is not known, and a merged copy writes it as noon. Clear it there to take it back."),
                            Provenance.Chosen);
            case "Takeout sidecar":
                return Make(L("When"), Pretty(t),
                            L("No copy carries a capture date inside the file. Google Takeout's sidecar records the instant it was taken; the local time follows from the timezone below."),
                            Provenance.Read);
            case "video container":
                return Make(L("When"), Pretty(t),
                            L("The video container records its creation instant in UTC; the local time follows from the timezone below."),
                            Provenance.Read);
            case "Pixel filename (UTC)":
            case "epoch filename (UTC)":
                return Make(L("When"), Pretty(t),
                            L($"The filename is an absolute instant — {(r.TimeSource == "Pixel filename (UTC)" ? L("Google Pixel names files in UTC") : L("the number is seconds since 1970"))} — and the local time follows from the timezone below."),
                            Provenance.Read);
            case "filename":
                return Make(L("When"), Pretty(t),
                            L("No capture date inside any copy. The filename carries a date and time, which phones write as the local clock."),
                            Provenance.Read);
            case "WhatsApp filename (date only)":
                return Make(L("When"), PrettyDay(t),
                            L("No capture date inside any copy. The WhatsApp filename carries the day only; the time of day is unknown."),
                            Provenance.Inferred);
            default: break;
        }
        if (r.TimeSource.StartsWith("mtime", StringComparison.Ordinal))
        {
            return Make(L("When"), Pretty(t),
                        L("No copy carries a capture date. This is the file's modification time, which is often when it was copied or exported — not when it was taken."),
                        Provenance.Inferred);
        }
        var claims = new HashSet<string>();
        foreach (var f in a.Files) if (f.CapturedAt != null) claims.Add(f.CapturedAt);
        var from = a.Files.FirstOrDefault(f => f.CapturedAt == t)?.Name ?? L("the photograph");
        if (claims.Count > 1)
        {
            var others = string.Join(", ", claims.Where(x => x != t).OrderBy(x => x, StringComparer.Ordinal).Select(Pretty));
            return Make(L("When"), Pretty(t),
                        L($"The copies disagree — {from} says {Pretty(t)}, others say {others}. The earliest is used: a later date is usually an export or edit, never an earlier capture."),
                        Provenance.Read);
        }
        return Make(L("When"), Pretty(t),
                    L($"Read from the capture date recorded in {from}."), Provenance.Read);
    }

    public static Step Zone(Asset a)
    {
        if (a.Resolution is not { } r)
        {
            return Make(L("Timezone"), L("Unknown"), L("Not resolved yet."), Provenance.Unknown);
        }
        var o = r.UtcOffset ?? "—";
        if (r.ZoneSource.StartsWith("clock + ", StringComparison.Ordinal))
        {
            var src = r.ZoneSource["clock + ".Length..].Replace(" instant", "");
            return Make(L("Timezone"), o,
                        L($"Worked out exactly: the photograph records its local clock, and the {Ldyn(src).ToLowerInvariant()} records the same moment as an absolute instant. The difference between them is the offset."),
                        Provenance.Read);
        }
        switch (r.ZoneSource)
        {
            case "you corrected it":
                return Make(L("Timezone"), o,
                            L($"You corrected this. The file recorded the right instant under the wrong offset — contradicted by photographs taken at the same place and time — so the instant was kept and the local time follows from {o}."),
                            Provenance.Chosen);
            case "nearest photo in time":
                return Make(L("Timezone"), o,
                            L($"This photograph's time is an absolute instant with no local clock. The nearest photograph in time that records its own offset, within two days, uses {o}."),
                            Provenance.Inferred);
            case "tag":
                return Make(L("Timezone"), o,
                            L("The photograph records its own offset from UTC."), Provenance.Read);
            case "you chose it":
                return Make(L("Timezone"), o,
                            L($"No copy records an offset. You chose {o} for this day in Dates & places; it can be taken back there."),
                            Provenance.Chosen);
            case "from a nearby photo's own offset":
                return Make(L("Timezone"), o,
                            L($"No copy records an offset. Photographs taken within 300 km of here that do record one use {o}, preferring the same month so daylight saving matches."),
                            Provenance.Inferred);
            case "nearest dated photo":
                return Make(L("Timezone"), o,
                            L($"No copy records an offset and nothing nearby does. A photograph from within two days records {o}; the zone is assumed not to have changed."),
                            Provenance.Inferred);
            default:
                return Make(L("Timezone"), L("Unknown"),
                            L("No copy records an offset and nothing close enough does. Without one this time cannot be ordered against photographs from other zones."),
                            Provenance.Unknown);
        }
    }

    public static Step Place(Asset a, Resolver.Params p)
    {
        if (a.Resolution is not { } r || r.Lat is not { } la || r.Lon is not { } lo)
        {
            var hadFix = a.Files.Any(f => f.Lat != null);
            return Make(L("Where"), L("Unknown"),
                        hadFix ? L("Not resolved yet.")
                               : L("No copy has GPS, and no photograph with GPS was taken close enough in time on the same day."),
                        Provenance.Unknown);
        }
        var at = PlaceLabel(la, lo);
        var src = r.PlaceSource;
        if (src == "measured")
        {
            var from = a.Files.FirstOrDefault(f => f.Lat != null)?.Name ?? L("the photograph");
            return Make(L("Where"), at, L($"GPS recorded in {from}: {PrettyPlace(la, lo)}."), Provenance.Read);
        }
        if (src == "you entered it")
        {
            return Make(L("Where"), at,
                        L("No copy has GPS. You entered this place in Fill in; clear it there to take it back."),
                        Provenance.Chosen);
        }
        if (src == "you confirmed it")
        {
            return Make(L("Where"), at,
                        L("No copy has GPS. The app worked this place out and you accepted it; clear it in Fill in to take it back."),
                        Provenance.Chosen);
        }
        if (src.StartsWith("your rule: ", StringComparison.Ordinal))
        {
            return Make(L("Where"), at,
                        L($"No copy has GPS and no photograph nearby in time could place it. You set a rule — “{src["your rule: ".Length..]}” — and this photograph falls under it. Remove the rule in Dates & places to take it back."),
                        Provenance.Chosen);
        }
        if (src == "sidecar GPS")
        {
            return Make(L("Where"), at,
                        L("No GPS inside the file. Google Takeout's sidecar carries the camera's fix."),
                        Provenance.Read);
        }
        if (src == "same folder, same place")
        {
            var folder = a.Files.Select(f => f.Album).FirstOrDefault(x => x != null) is { } al ? $"“{al}”" : L("its folder");
            return Make(L("Where"), at,
                        L($"No copy has GPS, and nothing on the same day is close enough in time. Every photograph in {folder} that does have GPS lies within {(int)p.DayRadiusKM} km of the others, so the folder names one place and this one is placed at its centre."),
                        Provenance.Inferred);
        }
        if (src == "same day, same place")
        {
            return Make(L("Where"), at,
                        L($"No copy has GPS. Every photograph with GPS from the same day lies within {(int)p.DayRadiusKM} km of the others, so this one is placed at their centre."),
                        Provenance.Inferred);
        }
        if (src.StartsWith("nearest fix", StringComparison.Ordinal))
        {
            var minutes = src.Split(',', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is { } m ? TrimSpaces(m) : "";
            return Make(L("Where"), at,
                        L($"No copy has GPS. The nearest photograph with GPS on the same day was taken {Ldyn(minutes)} away, inside the {(int)p.TravelMinutes}-minute travel bound; its position is used."),
                        Provenance.Inferred);
        }
        return Make(L("Where"), at, Ldyn(src), Provenance.Inferred);
    }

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

    // MARK: reading the catalog

    public static Asset? Load(Catalog c, int cluster)
    {
        var method = "single";
        Resolver.Resolved? res = null;
        using (var st = c.TryPrepare("""
            SELECT c.method, r.local_time, r.time_source, r.utc_offset, r.zone_source,
                   r.lat, r.lon, r.place_source, r.instant, r.cluster_id
            FROM cluster c LEFT JOIN resolution r ON r.cluster_id = c.id WHERE c.id = ?;
            """))
        {
            if (st == null) return null;
            st.Bind(1, cluster);
            if (!st.Step()) return null;
            method = st.Text(0) ?? "single";
            if (!st.IsNull(9))
            {
                res = new Resolver.Resolved
                {
                    ClusterID = cluster, LocalTime = st.Text(1), TimeSource = st.Text(2) ?? "none",
                    UtcOffset = st.Text(3), ZoneSource = st.Text(4) ?? "none",
                    Lat = st.DoubleOrNull(5), Lon = st.DoubleOrNull(6),
                    PlaceSource = st.Text(7) ?? "none", Instant = st.DoubleOrNull(8),
                };
            }
        }

        var files = new System.Collections.Generic.List<FileClaim>();
        using (var fs = c.TryPrepare("""
            SELECT f.id, f.path, m.role, m.reason, f.captured_at, f.utc_offset, f.lat, f.lon,
                   f.model, f.size, f.width, f.height,
                   f.utc_instant, f.utc_source, f.name_local, f.name_rule, f.sidecar, f.album, f.name_utc
            FROM member m JOIN file f ON f.id = m.file_id WHERE m.cluster_id = ?
            ORDER BY CASE m.role WHEN 'canonical' THEN 0 ELSE 1 END, f.size DESC;
            """))
        {
            if (fs != null)
            {
                fs.Bind(1, cluster);
                while (fs.Step())
                {
                    var fc = new FileClaim
                    {
                        Id = fs.Int(0), Path = fs.Text(1) ?? "", Role = fs.Text(2) ?? "",
                        Reason = fs.Text(3), CapturedAt = fs.Text(4), UtcOffset = fs.Text(5),
                        Lat = fs.DoubleOrNull(6), Lon = fs.DoubleOrNull(7),
                        Model = fs.Text(8), Bytes = fs.Long(9), Width = fs.Int(10), Height = fs.Int(11),
                    };
                    fc.UtcInstant = fs.IsNull(12) ? (fs.IsNull(18) ? null : fs.Double(18)) : fs.Double(12);
                    fc.UtcSource = fs.IsNull(12) ? (fs.IsNull(18) ? null : fs.Text(15)) : fs.Text(13);
                    fc.NameClock = fs.Text(14); fc.NameRule = fs.Text(15);
                    fc.Sidecar = fs.Text(16) is { } sc ? Paths.FileName(sc) : null;
                    fc.Album = fs.Text(17);
                    files.Add(fc);
                }
            }
        }
        return new Asset { ClusterID = cluster, Method = method, Files = files, Resolution = res };
    }

    public sealed record Row
    {
        public int Id { get; init; }               // cluster id
        public string? LocalTime { get; init; }
        public string TimeSource { get; init; } = "";
        public string ZoneSource { get; init; } = "";
        public string PlaceSource { get; init; } = "";
        public int Copies { get; init; }
        public string Path { get; init; } = "";
    }

    public enum Filter { Inferred, NoZone, NoPlace, Duplicates, Live, Chosen, All }

    /// `Filter.allCases`, in declaration order.
    public static readonly Filter[] FilterAllCases =
        { Filter.Inferred, Filter.NoZone, Filter.NoPlace, Filter.Duplicates, Filter.Live, Filter.Chosen, Filter.All };

    public static string RawValue(this Filter f) => f switch
    {
        Filter.Inferred => "Estimated",
        Filter.NoZone => "No timezone",
        Filter.NoPlace => "No place",
        Filter.Duplicates => "Duplicates",
        Filter.Live => "Live Photos",
        Filter.Chosen => "Chosen by you",
        _ => "Everything",
    };

    public static Filter? FilterFrom(string? s) => s switch
    {
        "Estimated" => Filter.Inferred,
        "No timezone" => Filter.NoZone,
        "No place" => Filter.NoPlace,
        "Duplicates" => Filter.Duplicates,
        "Live Photos" => Filter.Live,
        "Chosen by you" => Filter.Chosen,
        "Everything" => Filter.All,
        _ => null,
    };

    public static string Id(this Filter f) => f.RawValue();

    public static string Sql(this Filter f) => f switch
    {
        Filter.Inferred => "(r.time_source LIKE 'mtime%' OR r.time_source LIKE '%date only%' OR (r.zone_source NOT IN ('tag','none','you chose it') AND r.zone_source NOT LIKE 'clock + %') OR r.place_source NOT IN ('measured','sidecar GPS','none'))",
        Filter.NoZone => "r.utc_offset IS NULL",
        Filter.NoPlace => "r.lat IS NULL",
        Filter.Duplicates => "EXISTS (SELECT 1 FROM member d WHERE d.cluster_id = c.id AND d.role = 'duplicate')",
        Filter.Live => "EXISTS (SELECT 1 FROM member d WHERE d.cluster_id = c.id AND d.role = 'companion')",
        Filter.Chosen => "r.zone_source IN ('you chose it','you corrected it')",
        _ => "1",
    };

    public static (System.Collections.Generic.List<Row> Rows, int Total) List(Catalog c, Filter filter, int limit = 1500)
    {
        var @base = $"""
            FROM cluster c JOIN resolution r ON r.cluster_id = c.id
            JOIN member m ON m.cluster_id = c.id AND m.role = 'canonical'
            JOIN file f ON f.id = m.file_id
            WHERE {filter.Sql()}
            """;
        var total = c.ScalarInt($"SELECT COUNT(*) {@base};");
        var rows = new System.Collections.Generic.List<Row>();
        using (var st = c.TryPrepare(Fmt.F($"""
            SELECT c.id, r.local_time, r.time_source, r.zone_source, r.place_source, (SELECT COUNT(*) FROM member x WHERE x.cluster_id = c.id AND x.role IN ('canonical','duplicate')), f.path
            {@base} ORDER BY r.local_time DESC LIMIT {limit};
            """)))
        {
            if (st != null)
            {
                while (st.Step())
                {
                    rows.Add(new Row
                    {
                        Id = st.Int(0), LocalTime = st.Text(1),
                        TimeSource = st.Text(2) ?? "none", ZoneSource = st.Text(3) ?? "none",
                        PlaceSource = st.Text(4) ?? "none", Copies = st.Int(5),
                        Path = st.Text(6) ?? "",
                    });
                }
            }
        }
        return (rows, total);
    }
}
