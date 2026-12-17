using System.Text;
using System.Text.Json;

namespace PhotoMerge;

/// The stages that turn a catalog of extracted facts into groups and resolutions.
///
/// Both the app's `Engine` and the headless `Integration` harness call these, and
/// nothing else writes `cluster`, `member` or `resolution`. That is the point of
/// this file: for a stretch of development the app ran its own copy of tier C —
/// no pixel verification, no burst guard, no video tier — while every test and
/// every measurement ran `Clusterer`. The tested engine and the shipped engine had
/// quietly become two different programs.
public static class Pipeline
{
    // MARK: cluster

    public sealed record ClusterReport
    {
        public int Images { get; set; } = 0;
        public int Videos { get; set; } = 0;
        public int Recordings { get; set; } = 0;
        public int TierA { get; set; } = 0;
        public int TierB { get; set; } = 0;
        public int TierC { get; set; } = 0;
        public int TierD { get; set; } = 0;
        public int Duplicates { get; set; } = 0;
        public long Wasted { get; set; } = 0;
        public int LongestChain { get; set; } = 1;
        public int LivePhotos { get; set; } = 0;
        public int Assets { get; set; } = 0;
    }

    /// Every extracted still, as the cascade sees it.
    public static List<Clusterer.Item> ImageItems(Catalog c)
    {
        var items = new List<Clusterer.Item>();
        using var st = c.TryPrepare("""
            SELECT id, sha256, pixel_hash, dhash64, size, width, height, thumb, captured_at, intact,
                   COALESCE(make, model) IS NOT NULL, lower(mime)
            FROM file WHERE state='extracted' AND kind='image' ORDER BY id;
            """);
        if (st != null)
        {
            while (st.Step())
            {
                items.Add(new Clusterer.Item
                {
                    Id = st.Int(0), Sha = st.Text(1), Pixel = st.Text(2),
                    Dhash = st.UInt64OrNull(3),
                    Bytes = st.Long(4), Width = st.Int(5), Height = st.Int(6),
                    Thumb = st.Blob(7),
                    CapturedAt = st.Text(8),
                    Damaged = !st.IsNull(9) && st.Int(9) == 0,
                    HasCamera = st.Int(10) != 0, Mime = st.Text(11),
                });
            }
        }
        return items;
    }

    public static ClusterReport Cluster(Catalog c, int radius)
    {
        var items = ImageItems(c);
        var rep = Clusterer.Cluster(items, radius: radius, decisions: Decisions(c, items.Select(x => (x.Id, x.Sha)).ToList()));

        // Videos take tier D: duration + sampled frames. A video whose duration
        // could not be read is still an asset — it just cannot be matched.
        // On Windows a video can also have a duration but no decodable frames (no
        // decoder for its codec): it is kept the same way, and never matched on
        // duration alone.
        var vids = new List<Clusterer.Video>();
        var unmatchable = new List<(int Id, long Bytes, string Reason)>();
        using (var st = c.TryPrepare("""
            SELECT id, duration, frames, size, width, height, thumb, captured_at, intact, sha256
            FROM file WHERE state='extracted' AND kind='video' ORDER BY id;
            """))
        {
            if (st != null)
            {
                while (st.Step())
                {
                    if (st.IsNull(1))
                    {
                        unmatchable.Add((st.Int(0), st.Long(3), "kept: duration unreadable, so it cannot be matched"));
                        continue;
                    }
                    var frames = VideoExtractor.Unpack(st.Blob(2));
                    // a video with no decodable frames still joins: it can never match another
                    // (SameRecording needs frames) but it can still be a Live Photo's clip
                    vids.Add(new Clusterer.Video
                    {
                        Id = st.Int(0), Duration = st.Double(1),
                        Frames = frames,
                        Bytes = st.Long(3), Pixels = (long)st.Int(4) * st.Int(5),
                        Thumb = st.Blob(6), CapturedAt = st.Text(7),
                        Damaged = !st.IsNull(8) && st.Int(8) == 0, Sha = st.Text(9),
                    });
                }
            }
        }
        var vrep = Clusterer.ClusterVideos(vids, decisions: Decisions(c, vids.Select(x => (x.Id, x.Sha)).ToList()));

        // Live Photos: a still and its clip are one photograph (Companions).
        var meta = new Dictionary<int, (string? Cid, string Path)>();
        using (var st = c.TryPrepare("SELECT id, content_id, path FROM file WHERE state='extracted';"))
        {
            if (st != null)
            {
                while (st.Step()) { meta[st.Int(0)] = (st.Text(1), st.Text(2) ?? ""); }
            }
        }
        Companions.Side Side(int g, IEnumerable<int> ids, double duration = 0)
        {
            var idList = ids.ToList();
            var cids = new HashSet<string>(StringComparer.Ordinal);
            var stems = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in idList)
            {
                if (!meta.TryGetValue(id, out var m)) continue;
                if (m.Cid != null) cids.Add(m.Cid);
                stems.Add(Companions.Stem(m.Path));
            }
            return new Companions.Side { Group = g, ContentIDs = cids, Stems = stems, Duration = duration };
        }
        var stills = rep.Groups.Select((grp, g) => Side(g, grp.Members.Select(m => items[m].Id))).ToList();
        var movies = vrep.Groups.Select((grp, g) =>
            Side(g, grp.Members.Select(m => vids[m].Id), duration: vids[grp.Canonical].Duration)).ToList();
        var pairs = Companions.Pair(stills: stills, movies: movies);

        // A copy a person chose is kept, whatever the ranking says.
        var keep = new HashSet<string>(StringComparer.Ordinal);
        using (var st = c.TryPrepare("SELECT sha FROM keeper;"))
        {
            if (st != null)
            {
                while (st.Step()) { if (st.Text(0) is { } h) keep.Add(h); }
            }
        }
        var sha = new Dictionary<int, string>();
        if (keep.Count != 0)
        {
            using var st = c.TryPrepare("SELECT id, sha256 FROM file WHERE sha256 IS NOT NULL;");
            if (st != null)
            {
                while (st.Step()) { if (st.Text(1) is { } h) sha[st.Int(0)] = h; }
            }
        }
        bool Chosen(int id) => sha.TryGetValue(id, out var h) && keep.Contains(h);
        /// Members reordered so a chosen copy leads, and the bytes that leaves recoverable.
        /// `members` are indices into items or vids; `fileID` maps one to its file.
        (List<int> Ids, long Wasted, bool ByYou) Honour(List<int> members, Func<int, int> fileID,
                                                       Func<int, long> bytes)
        {
            bool IsChosen(int m) => Chosen(fileID(m));
            var i = members.FindIndex(IsChosen);
            if (i < 0 || i == 0)
            {
                return (members, members.Skip(1).Sum(bytes),
                        members.Count > 0 && IsChosen(members[0]));
            }
            var o = new List<int>(members);
            (o[0], o[i]) = (o[i], o[0]);
            return (o, o.Skip(1).Sum(bytes), true);
        }
        var pairedMovies = new HashSet<int>(pairs.Values.Select(p => p.Movie));

        c.Transaction(() =>
        {
            c.Run("DELETE FROM member; DELETE FROM cluster;");
            using var ci = c.Prepare("INSERT INTO cluster(method, size, wasted) VALUES(?,?,?);");
            using var mi = c.Prepare("INSERT INTO member(cluster_id, file_id, role, reason) VALUES(?,?,?,?);");
            void Insert(string method, long wasted, List<(int Id, string Reason)> members,
                        List<(int Id, string Role, string Reason)>? companions = null)
            {
                companions ??= new List<(int Id, string Role, string Reason)>();
                ci.Bind(1, method).Bind(2, members.Count + companions.Count).Bind(3, wasted).Done();
                var cid = c.LastInsertRowID;
                ci.Reset();
                for (var n = 0; n < members.Count; n++)
                {
                    var m = members[n];
                    mi.Bind(1, cid).Bind(2, m.Id).Bind(3, n == 0 ? "canonical" : "duplicate")
                      .Bind(4, m.Reason).Done(); mi.Reset();
                }
                foreach (var m in companions)
                {
                    mi.Bind(1, cid).Bind(2, m.Id).Bind(3, m.Role).Bind(4, m.Reason).Done(); mi.Reset();
                }
            }
            for (var gi = 0; gi < rep.Groups.Count; gi++)
            {
                var g = rep.Groups[gi] with { };
                var h = Honour(g.Members, fileID: m => items[m].Id, m => items[m].Bytes);
                g.Members = h.Ids;
                var comp = new List<(int Id, string Role, string Reason)>();
                var wasted = h.Wasted;
                if (pairs.TryGetValue(gi, out var pairing))
                {
                    var (mg, rule) = pairing;
                    var vg = vrep.Groups[mg];
                    wasted += vg.Wasted;
                    // The companion is the copy whose identifier names this still;
                    // any other copy of the same recording is a duplicate of it.
                    var stillIDs = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var m in g.Members)
                    {
                        if (meta.TryGetValue(items[m].Id, out var x) && x.Cid != null) stillIDs.Add(x.Cid);
                    }
                    bool Names(int m) => meta.TryGetValue(vids[m].Id, out var x) && x.Cid != null && stillIDs.Contains(x.Cid);
                    var ordered = vg.Members.OrderBy(m => Names(m) ? 0 : 1).ToList();
                    for (var n = 0; n < ordered.Count; n++)
                    {
                        var v = vids[ordered[n]];
                        comp.Add(n == 0
                            ? (v.Id, "companion", Fmt.F($"the motion of this Live Photo, {v.Duration:0.0}s — paired by {rule}"))
                            : (v.Id, "duplicate", "duplicate: another copy of the motion clip"));
                    }
                }
                Insert(g.Method, wasted, g.Members.Select((m, n) =>
                {
                    var it = items[m];
                    var whole = g.Members.Any(x => items[x].Damaged) && !it.Damaged;
                    // the first rule in the keep order that set it apart from the runner-up
                    string Why()
                    {
                        if (!(g.Members.Count > 1)) return "most pixels in this group";
                        var r2 = items[g.Members[1]];     // Swift's `r`, the runner-up
                        if (it.Pixels != r2.Pixels) return "most pixels in this group";
                        if (it.HasCamera != r2.HasCamera) return "as many pixels as another copy, and it names the camera";
                        if (it.FirstHand != r2.FirstHand) return "as many pixels as another copy, in the format the photo was taken in";
                        return "as many pixels as another copy, and the larger file";
                    }
                    var why = Why();
                    return (it.Id, n == 0
                        ? (h.ByYou && g.Members.Count > 1 ? "kept: you chose this copy"
                           : whole ? Fmt.F($"kept: {it.Width}×{it.Height}, {it.Bytes / 1024} KB — the whole file; another copy is cut short")
                           : Fmt.F($"kept: {it.Width}×{it.Height}, {it.Bytes / 1024} KB — {why}"))
                        : it.Damaged ? "duplicate: this file is cut short — part of it is missing"
                        : "duplicate: " + Describe(g.Method));
                }).ToList(), companions: comp);
            }
            for (var gi = 0; gi < vrep.Groups.Count; gi++)
            {
                if (pairedMovies.Contains(gi)) continue;
                var g = vrep.Groups[gi] with { };
                var h = Honour(g.Members, fileID: m => vids[m].Id, m => vids[m].Bytes);
                g.Members = h.Ids;
                Insert(g.Method, h.Wasted, g.Members.Select((m, n) =>
                {
                    var v = vids[m];
                    return (v.Id, n == 0
                        ? (h.ByYou && g.Members.Count > 1 ? "kept: you chose this copy"
                           : Fmt.F($"kept: {v.Duration:0.0}s, {v.Bytes / 1024} KB — most pixels in this group"))
                        : g.Method == "exact" ? "duplicate: byte-identical"
                        : "duplicate: same recording — you said so");
                }).ToList());
            }
            foreach (var u in unmatchable)
            {
                Insert("single", 0, new List<(int Id, string Reason)> { (u.Id, u.Reason) });
            }
            ci.Close(); mi.Close();

            c.Run("DELETE FROM pair;");
            using var pi = c.Prepare("INSERT OR REPLACE INTO pair(a, b, distance, outcome, mae_hi, mae_lo) VALUES(?,?,?,?,?,?);");
            foreach (var pr in rep.Pairs.Concat(vrep.Pairs))
            {
                pi.Bind(1, pr.A).Bind(2, pr.B).Bind(3, pr.Distance).Bind(4, pr.OutcomeValue.RawValue())
                  .Bind(5, pr.MaeHi).Bind(6, pr.MaeLo).Done(); pi.Reset();
            }
            pi.Close();
        });

        var r = new ClusterReport();
        r.Images = items.Count; r.Videos = vids.Count + unmatchable.Count;
        r.Recordings = vrep.Groups.Count - pairedMovies.Count + unmatchable.Count;
        r.LivePhotos = pairs.Count;
        r.TierA = rep.TierA; r.TierB = rep.TierB; r.TierC = rep.TierC; r.TierD = vrep.TierD;
        r.Assets = rep.Groups.Count + vrep.Groups.Count - pairedMovies.Count + unmatchable.Count;
        r.Duplicates = rep.Groups.Concat(vrep.Groups).Sum(g => Math.Max(0, g.Members.Count - 1));
        r.Wasted = rep.Groups.Concat(vrep.Groups).Sum(g => g.Wasted);
        r.LongestChain = rep.LongestChain;
        return r;
    }

    /// Stored verdicts, translated from content hashes to this run's file ids.
    public static Dictionary<Clusterer.PairKey, bool> Decisions(Catalog c, IReadOnlyList<(int Id, string? Sha)> items)
    {
        var idOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var it in items) { if (it.Sha is { } s && !idOf.ContainsKey(s)) idOf[s] = it.Id; }
        var @out = new Dictionary<Clusterer.PairKey, bool>();
        using var st = c.TryPrepare("SELECT sha_a, sha_b, same FROM pair_decision;");
        if (st != null)
        {
            while (st.Step())
            {
                if (st.Text(0) is not { } sa || !idOf.TryGetValue(sa, out var a)) continue;
                if (st.Text(1) is not { } sb || !idOf.TryGetValue(sb, out var b)) continue;
                @out[new Clusterer.PairKey(a, b)] = st.Int(2) != 0;
            }
        }
        return @out;
    }

    private static string? ShaOf(Catalog c, int id)
    {
        using var st = c.TryPrepare("SELECT sha256 FROM file WHERE id = ?;");
        if (st == null) return null;
        st.Bind(1, id);
        return st.Step() ? st.Text(0) : null;
    }

    /// Keep this file in whatever group it lands in; clears any other choice among
    /// `siblings`, so a group has one keeper. `nil` file clears them all.
    public static void Keep(Catalog c, int? file, IReadOnlyList<int> siblings)
    {
        string? Sha(int id) => ShaOf(c, id);
        c.TryTransaction(() =>
        {
            using var del = c.Prepare("DELETE FROM keeper WHERE sha = ?;");
            foreach (var id in siblings)
            {
                if (Sha(id) is not { } s) continue;
                del.Bind(1, s).Done(); del.Reset();
            }
            del.Close();
            if (file is { } f && Sha(f) is { } h)
            {
                using var st = c.Prepare("INSERT OR REPLACE INTO keeper(sha, chosen_at) VALUES(?,?);");
                st.Bind(1, h).Bind(2, Clock.Now()).Done();
            }
        });
    }

    /// Record a person's verdict on two files; `nil` withdraws it.
    public static void Decide(Catalog c, int fileA, int fileB, bool? same)
    {
        string? Sha(int id) => ShaOf(c, id);
        if (Sha(fileA) is not { } x || Sha(fileB) is not { } y) return;
        var (a, b) = string.CompareOrdinal(x, y) < 0 ? (x, y) : (y, x);
        c.TryTransaction(() =>
        {
            if (same is { } s)
            {
                using var st = c.Prepare("INSERT OR REPLACE INTO pair_decision(sha_a, sha_b, same, decided_at) VALUES(?,?,?,?);");
                st.Bind(1, a).Bind(2, b).Bind(3, s ? 1 : 0).Bind(4, Clock.Now()).Done();
            }
            else
            {
                using var st = c.Prepare("DELETE FROM pair_decision WHERE sha_a = ? AND sha_b = ?;");
                st.Bind(1, a).Bind(2, b).Done();
            }
        });
    }

    public static string Describe(string method)
    {
        switch (method)
        {
            case "chosen": return "you said these are the same photograph";
            case "exact": return "byte-identical";
            case "same image": return "same image content, different encoding";
            default: return "perceptually identical, confirmed against the pixels";
        }
    }

    // MARK: resolve

    /// Every claim each cluster's files make — the resolver's only input.
    public static List<Resolver.Input> Claims(Catalog c)
    {
        var byCluster = new Dictionary<int, Resolver.Input>();
        using var st = c.TryPrepare("""
            SELECT m.cluster_id, f.captured_at, f.utc_offset, f.lat, f.lon, f.mtime,
                   f.ev, f.rel_path, f.model,
                   f.utc_instant, f.utc_source, f.name_local, f.name_utc, f.name_rule, f.sc_lat, f.sc_lon,
                   f.album
            FROM member m JOIN file f ON f.id = m.file_id
            ORDER BY m.cluster_id, f.id;
            """);
        if (st != null)
        {
            while (st.Step())
            {
                var cid = st.Int(0);
                if (!byCluster.TryGetValue(cid, out var inp)) inp = new Resolver.Input { ClusterID = cid };
                inp.Claims.Add(new Resolver.Claim
                {
                    CapturedAt = st.Text(1), UtcOffset = st.Text(2),
                    Lat = st.DoubleOrNull(3),
                    Lon = st.DoubleOrNull(4),
                    Mtime = st.Double(5),
                    Ev = st.DoubleOrNull(6),
                    FileName = st.Text(7) is { } rel ? Paths.FileName(rel) : null,
                    Model = st.Text(8),
                    // a container's or sidecar's instant, else one from the filename
                    UtcInstant = st.IsNull(9) ? st.DoubleOrNull(12) : st.Double(9),
                    UtcSource = st.IsNull(9) ? (st.IsNull(12) ? null : st.Text(13)) : st.Text(10),
                    NameLocal = st.Text(11), NameRule = st.Text(11) != null ? st.Text(13) : null,
                    SidecarLat = st.DoubleOrNull(14),
                    SidecarLon = st.DoubleOrNull(15),
                    Album = st.Text(16),
                });
                byCluster[cid] = inp;
            }
        }
        // Sorted, so the resolver sees the same order on every run.
        return byCluster.Values.OrderBy(i => i.ClusterID).ToList();
    }

    /// Corrected offsets, from content hashes to this grouping's clusters.
    public static Dictionary<int, Resolver.Fix> Fixes(Catalog c)
    {
        var @out = new Dictionary<int, Resolver.Fix>();
        using var st = c.TryPrepare("""
            SELECT m.cluster_id, z.utc_offset, z.keep_clock FROM zone_fix z
            JOIN file f ON f.sha256 = z.sha JOIN member m ON m.file_id = f.id;
            """);
        if (st != null)
        {
            while (st.Step())
            {
                if (st.Text(1) is { } o) @out[st.Int(0)] = new Resolver.Fix { Offset = o, KeepClock = st.Int(2) != 0 };
            }
        }
        return @out;
    }

    /// Correct these clusters' offsets, or withdraw with nil. By default the instant
    /// stands and the clock moves (a correct moment stored under the wrong zone);
    /// with `keepClock` the clock stands and the instant moves (a camera on local time
    /// whose import stamped a home offset) — review finding 13.
    public static void Fix(Catalog c, IReadOnlyList<(int Cluster, string? Offset)> changes, bool keepClock = false)
    {
        c.TryTransaction(() =>
        {
            using var shas = c.Prepare("SELECT f.sha256 FROM member m JOIN file f ON f.id = m.file_id WHERE m.cluster_id = ? AND f.sha256 IS NOT NULL;");
            using var ins = c.Prepare("INSERT OR REPLACE INTO zone_fix(sha, utc_offset, chosen_at, keep_clock) VALUES(?,?,?,?);");
            using var del = c.Prepare("DELETE FROM zone_fix WHERE sha = ?;");
            foreach (var ch in changes)
            {
                shas.Bind(1, ch.Cluster);
                var hs = new List<string>();
                while (shas.Step()) { if (shas.Text(0) is { } h) hs.Add(h); }
                shas.Reset();
                foreach (var h in hs)
                {
                    if (ch.Offset is { } o) { ins.Bind(1, h).Bind(2, o).Bind(3, Clock.Now()).Bind(4, keepClock ? 1 : 0).Done(); ins.Reset(); }
                    else { del.Bind(1, h).Done(); del.Reset(); }
                }
            }
            shas.Close(); ins.Close(); del.Close();
        });
    }

    public static List<Resolver.PlaceRule> Rules(Catalog c)
    {
        var @out = new List<Resolver.PlaceRule>();
        using var st = c.TryPrepare("SELECT id, folder, day_from, day_to, lat, lon, label FROM place_rule ORDER BY id;");
        if (st != null)
        {
            while (st.Step())
            {
                @out.Add(new Resolver.PlaceRule
                {
                    Id = st.Int(0), Folder = st.Text(1),
                    DayFrom = st.IntOrNull(2), DayTo = st.IntOrNull(3),
                    Lat = st.Double(4), Lon = st.Double(5), Label = st.Text(6) ?? "",
                });
            }
        }
        return @out;
    }

    public static void AddRule(Catalog c, string? folder, int? from, int? to, double lat, double lon, string label)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("INSERT INTO place_rule(folder, day_from, day_to, lat, lon, label, created) VALUES(?,?,?,?,?,?,?);");
            st.Bind(1, folder).Bind(2, from).Bind(3, to).Bind(4, lat).Bind(5, lon).Bind(6, label)
              .Bind(7, Clock.Now()).Done();
        });
    }

    public static void DeleteRule(Catalog c, int id)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM place_rule WHERE id = ?;");
            st.Bind(1, id).Done();
        });
    }

    public static Dictionary<int, string> Picks(Catalog c)
    {
        var @out = new Dictionary<int, string>();
        using var st = c.TryPrepare("SELECT day, utc_offset FROM zone_pick;");
        if (st != null)
        {
            while (st.Step()) { if (st.Text(1) is { } o) @out[st.Int(0)] = o; }
        }
        return @out;
    }

    // MARK: dials, as stored

    /// The stored JSON keeps the keys Swift's JSONEncoder writes — `dayRadiusKM`,
    /// `travelMinutes`, `batchThreshold` — so a catalog moves between the two apps.
    /// As with Swift's synthesized Codable, every key must be present and of the
    /// right type, or the defaults are used.
    public static Resolver.Params Params(Catalog c)
    {
        if (c.Setting("resolver") is not { } json) return new Resolver.Params();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("dayRadiusKM", out var day) || day.ValueKind != JsonValueKind.Number
                || !root.TryGetProperty("travelMinutes", out var travel) || travel.ValueKind != JsonValueKind.Number
                || !root.TryGetProperty("batchThreshold", out var batch) || batch.ValueKind != JsonValueKind.Number
                || !batch.TryGetInt32(out var threshold))
                return new Resolver.Params();
            return new Resolver.Params
            {
                DayRadiusKM = day.GetDouble(), TravelMinutes = travel.GetDouble(), BatchThreshold = threshold,
            };
        }
        catch { return new Resolver.Params(); }
    }

    public static void SetParams(Catalog c, Resolver.Params p)
    {
        try
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("dayRadiusKM", p.DayRadiusKM);
                w.WriteNumber("travelMinutes", p.TravelMinutes);
                w.WriteNumber("batchThreshold", p.BatchThreshold);
                w.WriteEndObject();
            }
            c.SetSetting("resolver", Encoding.UTF8.GetString(ms.ToArray()));
        }
        catch { }
    }

    public static int Radius(Catalog c) => Fmt.ParseInt(c.Setting("radius")) ?? 4;
    public static void SetRadius(Catalog c, int r) => c.SetSetting("radius", Fmt.F($"{r}"));

    public sealed record Resolution
    {
        public List<Resolver.Input> Inputs { get; set; } = new();
        public List<Resolver.Resolved> Resolved { get; set; } = new();
        public Resolver.Stats Stats { get; set; } = new();
    }

    /// Resolve time, place and zone, honouring the person's choices, and store it.
    public static Resolution Resolve(Catalog c)
    {
        var inputs = Claims(c);
        var (resolved, stats) = Resolver.Resolve(inputs, picks: Picks(c), @params: Params(c), fixes: Fixes(c),
                                                 rules: Rules(c), manual: Manual.Load(c));
        c.Transaction(() =>
        {
            c.Run("DELETE FROM resolution;");
            using var st = c.Prepare("""
                INSERT INTO resolution(cluster_id, local_time, time_source, utc_offset,
                    zone_source, lat, lon, place_source, instant)
                VALUES(?,?,?,?,?,?,?,?,?);
                """);
            foreach (var r in resolved)
            {
                st.Bind(1, r.ClusterID).Bind(2, r.LocalTime).Bind(3, r.TimeSource)
                  .Bind(4, r.UtcOffset).Bind(5, r.ZoneSource)
                  .Bind(6, r.Lat).Bind(7, r.Lon).Bind(8, r.PlaceSource)
                  .Bind(9, r.Instant);
                st.Done(); st.Reset();
            }
        });
        return new Resolution { Inputs = inputs, Resolved = resolved, Stats = stats };
    }
}
