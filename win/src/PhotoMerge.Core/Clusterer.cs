using System.Numerics;

namespace PhotoMerge;

/// The identity cascade, as a pure function over facts (PLAN §7.1).
/// Kept out of `Engine` so it can be tested without a UI or an actor.
public static class Clusterer
{
    public sealed record Item
    {
        public int Id { get; init; }
        public string? Sha { get; init; }
        public string? Pixel { get; init; }
        public ulong? Dhash { get; init; }
        public long Bytes { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        /// 64x64 grayscale, for verification. Without it a candidate cannot be
        /// confirmed and is left unmerged.
        public byte[]? Thumb { get; set; } = null;
        /// As recorded, "YYYY:MM:DD HH:MM:SS". Two copies of one photograph carry
        /// the same one; two frames of a burst do not.
        public string? CapturedAt { get; set; } = null;
        /// The container shows the file was cut short: never kept over a whole copy.
        public bool Damaged { get; set; } = false;
        /// The file names the camera that took it. A copy passed through a chat app or
        /// an exporter usually does not.
        public bool HasCamera { get; set; } = false;
        /// "image/heic" and the like, lower case.
        public string? Mime { get; set; } = null;
        public long Pixels => (long)Width * Height;
        /// A format a camera or a screen writes first-hand, against one that is usually
        /// a conversion: a HEIC exported as JPEG comes out larger than its source, so
        /// size alone kept the conversion (measured on real photographs, Dec 2026).
        public bool FirstHand => (Mime ?? "") switch
        {
            "image/heic" or "image/heif" or "image/png" or "image/tiff" or "image/x-adobe-dng" or "image/dng" => true,
            _ => false,
        };
    }

    /// Mean absolute difference between two equal-length grayscale buffers, 0...255.
    public static double Mae(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 255;
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    /// Box-downsample a square grayscale buffer to `to`x`to`.
    public static byte[] Shrink(byte[] g, int from, int to)
    {
        if (!(from > to && from * from == g.Length && from % to == 0)) return g;
        var f = from / to;
        var @out = new byte[to * to];
        for (var y = 0; y < to; y++)
        {
            for (var x = 0; x < to; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < f; dy++) { for (var dx = 0; dx < f; dx++) { sum += g[(y * f + dy) * from + x * f + dx]; } }
                @out[y * to + x] = (byte)(sum / (f * f));
            }
        }
        return @out;
    }

    /// The largest mean difference over any one cell of an 8×8 grid laid on two 64×64
    /// buffers. A re-encode or a resize spreads its small errors over the whole frame;
    /// two different screenshots, two pages, a moved subject or an added caption differ
    /// a great deal in one place and hardly at all elsewhere — which the whole-frame
    /// mean cannot see.
    public static double WorstCell(byte[] a, byte[] b)
    {
        if (!(a.Length == 64 * 64 && b.Length == a.Length)) return 255;
        var worst = 0;
        for (var cy = 0; cy < 8; cy++)
        {
            for (var cx = 0; cx < 8; cx++)
            {
                var sum = 0;
                for (var y = 0; y < 8; y++) { for (var x = 0; x < 8; x++)
                {
                    var i = (cy * 8 + y) * 64 + cx * 8 + x;
                    sum += Math.Abs(a[i] - b[i]);
                } }
                worst = Math.Max(worst, sum);
            }
        }
        return (double)worst / 64;
    }

    public enum Verdict { Confirm, Reject, Review }

    // MARK: - tier D, video

    public sealed record Video
    {
        public int Id { get; init; }
        public double Duration { get; init; }
        public List<ulong> Frames { get; init; } = new();
        public long Bytes { get; init; }
        public long Pixels { get; init; }
        public byte[]? Thumb { get; set; } = null;
        public string? CapturedAt { get; set; } = null;
        public bool Damaged { get; set; } = false;
        public string? Sha { get; set; } = null;
    }

    /// Containers round differently, so an exact duration match is too strict.
    public static double DurationTolerance = 0.15;
    /// Per-frame dHash distance allowed. Generous because a re-encode shifts the
    /// sampled instant slightly, and a frame 40 ms away looks different.
    public static int FrameDistance = 8;

    /// Two videos are the same recording when the duration agrees and every sampled
    /// frame agrees. Both conditions matter: duration alone matches any two clips of
    /// the same length, frames alone match a static scene.
    public static bool SameRecording(Video a, Video b)
    {
        if (!(Math.Abs(a.Duration - b.Duration) <= DurationTolerance)) return false;
        if (a.Frames.Count == 0 || a.Frames.Count != b.Frames.Count) return false;
        for (var i = 0; i < a.Frames.Count; i++)
        {
            if (BKTree.Distance(a.Frames[i], b.Frames[i]) > FrameDistance) return false;
        }
        return true;
    }

    private static int Rounded(double d) => (int)Math.Round(d, MidpointRounding.AwayFromZero);

    /// Group videos. Byte-identical files are one recording. Two different files of
    /// the same length whose sampled frames agree are *probably* one recording
    /// re-encoded — but a fixed camera filming two events, or two dark clips with
    /// different sound, look exactly the same to three frames (audit D4). So such a
    /// pair is never joined on the machine's word: it is put to the person, and joined
    /// or kept apart as they say. Two clips recorded at different instants are
    /// different recordings however alike they look.
    public static Report ClusterVideos(IReadOnlyList<Video> vids, Dictionary<PairKey, bool>? decisions = null)
    {
        decisions ??= new Dictionary<PairKey, bool>();
        var r = new Report { Groups = new() };
        if (vids.Count == 0) return r;
        var ds = new DisjointSet(vids.Count);

        var bySha = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < vids.Count; i++)
        {
            if (vids[i].Sha is not { } s) continue;
            if (bySha.TryGetValue(s, out var j)) { ds.Union(j, i); r.TierA += 1; } else { bySha[s] = i; }
        }

        // bucket by rounded duration so this stays near-linear instead of N^2
        var byDur = new Dictionary<int, List<int>>();
        for (var i = 0; i < vids.Count; i++)
        {
            var k = Rounded(vids[i].Duration);
            if (!byDur.TryGetValue(k, out var l)) byDur[k] = l = new List<int>();
            l.Add(i);
        }

        for (var i = 0; i < vids.Count; i++)
        {
            var v = vids[i];
            var d = Rounded(v.Duration);
            foreach (var bucket in new[] { d - 1, d, d + 1 })
            {
                if (!byDur.TryGetValue(bucket, out var js)) continue;
                foreach (var j in js)
                {
                    if (!(j > i)) continue;
                    var w = vids[j];
                    if (ds.Find(i) == ds.Find(j)) continue;                 // the same bytes
                    (double Hi, double Lo)? m = (v.Thumb != null && w.Thumb != null) ? Measure(v.Thumb, w.Thumb) : null;
                    void Record(Pair.Outcome o)
                    {
                        var n = Math.Min(v.Frames.Count, w.Frames.Count);
                        var dist = 0;
                        for (var f = 0; f < n; f++) dist = Math.Max(dist, BKTree.Distance(v.Frames[f], w.Frames[f]));
                        r.Pairs.Add(new Pair
                        {
                            A = Math.Min(v.Id, w.Id), B = Math.Max(v.Id, w.Id), Distance = dist,
                            OutcomeValue = o, MaeHi = m?.Hi, MaeLo = m?.Lo,
                        });
                    }
                    if (decisions.TryGetValue(new PairKey(v.Id, w.Id), out var said))
                    {
                        if (said) { ds.Union(i, j); r.TierD += 1; Record(Pair.Outcome.YouSame); } else { Record(Pair.Outcome.YouDifferent); }
                        continue;
                    }
                    if (v.CapturedAt is { } ca && w.CapturedAt is { } cb && ca != cb)
                    {
                        r.Separated += 1; continue;
                    }
                    if (!SameRecording(v, w)) { r.Rejected += 1; continue; }
                    // the middle frame must survive the slope test too
                    if (v.Thumb is { } ta && w.Thumb is { } tb && Verify(ta, tb, local: false) == Verdict.Reject)
                    {
                        r.Rejected += 1; continue;
                    }
                    r.NeedsReview += 1; Record(Pair.Outcome.Variant);
                }
            }
        }
        // A "same" verdict stands whatever the buckets say: the person looked.
        var index = new Dictionary<int, int>();
        for (var i = 0; i < vids.Count; i++) index[vids[i].Id] = i;
        foreach (var (k, same) in decisions)
        {
            if (!same) continue;
            if (index.TryGetValue(k.A, out var i) && index.TryGetValue(k.B, out var j) && ds.Find(i) != ds.Find(j))
            {
                ds.Union(i, j); r.TierD += 1;
                r.Pairs.Add(new Pair { A = k.A, B = k.B, Distance = -1, OutcomeValue = Pair.Outcome.YouSame, MaeHi = null, MaeLo = null });
            }
        }

        var comps = new Dictionary<int, List<int>>();
        for (var i = 0; i < vids.Count; i++)
        {
            var root = ds.Find(i);
            if (!comps.TryGetValue(root, out var l)) comps[root] = l = new List<int>();
            l.Add(i);
        }
        // In the order of each group's first member, never the dictionary's: group
        // order becomes cluster ids, and those break ties further on (audit R2).
        foreach (var members in comps.Values.OrderBy(ms => ms.Count == 0 ? 0 : ms.Min()))
        {
            var ranked = members
                .OrderBy(m => vids[m].Damaged ? 1 : 0)
                .ThenByDescending(m => vids[m].Pixels)
                .ThenByDescending(m => vids[m].Bytes)
                .ThenBy(m => vids[m].Id)
                .ToList();
            long wasted = ranked.Skip(1).Sum(m => vids[m].Bytes);
            var exact = new HashSet<string>(members.Select(m => vids[m].Sha ?? $"?{m}"), StringComparer.Ordinal).Count == 1;
            r.Groups.Add(new Group
            {
                Members = ranked, Canonical = ranked[0],
                Method = members.Count == 1 ? "single" : exact ? "exact" : "same recording",
                Wasted = wasted,
            });
            r.LongestChain = Math.Max(r.LongestChain, members.Count);
        }
        r.Groups = r.Groups.OrderByDescending(g => g.Wasted).ThenBy(g => g.Members.Count == 0 ? 0 : g.Members.Min()).ToList();
        return r;
    }

    /// Comparing at ONE resolution is not enough. Measured on a real library, all
    /// eleven candidate pairs scored under 8 at 16x16 — including nine pairs of
    /// genuinely different photographs. The *slope* separates them:
    ///
    ///     flat and low   → one photograph, re-encoded        → confirm
    ///     flat and mid   → same frame, different grade       → review (a variant)
    ///     rising         → detail diverges, different photos → reject
    public const double ConfirmMAE = 4.0;     // at 64x64
    public const double MaxSlope = 2.0;       // 64x64 minus 16x16

    /// The two numbers `verify` decides on, exposed so the UI can show them.
    public static (double Hi, double Lo) Measure(byte[] a, byte[] b)
    {
        return (Mae(a, b), Mae(Shrink(a, from: 64, to: 16), Shrink(b, from: 64, to: 16)));
    }

    /// The most any one cell of the frame may differ in a pair merged without asking.
    /// Measured on drawn photographs and screenshots re-encoded down to quality 30 and
    /// resized down to 320 px: no true copy exceeded 3.0. A burst frame whose subject
    /// had moved, which the whole-frame mean confirmed at under 2, scored 8.5 to 47.
    public const double ConfirmWorstCell = 6.0;

    /// How far past the dial two stills that carry the *same capture second* are still
    /// compared. On real photographs, one in twelve true copies (a HEIC exported as
    /// JPEG, a half-size re-save) sat at 5 to 7 — just outside the dial of 4 — and was
    /// never looked at. Such a pair is never joined on the machine's word: it is put to
    /// the person.
    public const int NearRadius = 8;

    /// `local: false` leaves the worst-cell test out. Videos use that: a pair of clips
    /// sent to review has nowhere to be shown yet, and would simply go unmerged.
    public static Verdict Verify(byte[] a, byte[] b, bool local = true)
    {
        var (hi, lo) = Measure(a, b);
        var slope = hi - lo;
        if (slope > MaxSlope) return Verdict.Reject;          // different photographs
        if (hi > ConfirmMAE) return Verdict.Review;           // flat but not identical: a grade
        // Alike on the whole, but one part of the frame is not the same: something
        // moved, or was added. Never rejected on this alone — the pair is put to the
        // person, so nothing that was found before goes unfound (audit D3).
        if (local && WorstCell(a, b) > ConfirmWorstCell) return Verdict.Review;
        return Verdict.Confirm;                               // one photograph, re-encoded
    }

    /// Separation guard, before any pixel comparison (INHERITED §2.10).
    /// Copies of one photograph share a capture instant. Frames of a burst do not,
    /// however similar they look — nine shots of one scene minutes apart scored
    /// MAE 8 on a real library and were wrongly merged until this ran first.
    /// Returns true when the pair is *provably* two different photographs.
    public static bool DifferentMoments(Item a, Item b)
    {
        if (a.CapturedAt is not { } ta || b.CapturedAt is not { } tb) return false;
        return ta != tb;
    }

    /// Why two items can never be one photograph, whatever their pixels say — or nil
    /// when nothing rules it out. Every tier asks this before it joins anything.
    public static Pair.Outcome? Incompatible(Item a, Item b)
    {
        if (DifferentMoments(a, b)) return Pair.Outcome.Burst;
        if (!SameShape(a, b)) return Pair.Outcome.Rejected;
        // two blank frames agree on every pixel and prove nothing; only a shared
        // capture instant can say they are one photograph
        if (a.Thumb is { } t1 && Featureless(t1) && (a.CapturedAt == null || b.CapturedAt == null)) return Pair.Outcome.Unverifiable;
        if (b.Thumb is { } t2 && Featureless(t2) && (a.CapturedAt == null || b.CapturedAt == null)) return Pair.Outcome.Unverifiable;
        return null;
    }

    /// Two copies of one photograph keep its proportions (a rotation is normalised
    /// before hashing). A 4:3 frame and a square one are not the same image, whatever
    /// a square grid says. Unknown dimensions cannot object.
    public static bool SameShape(Item a, Item b)
    {
        if (!(a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0)) return true;
        var ra = (double)Math.Max(a.Width, a.Height) / Math.Min(a.Width, a.Height);
        var rb = (double)Math.Max(b.Width, b.Height) / Math.Min(b.Width, b.Height);
        return Math.Abs(ra - rb) / Math.Max(ra, rb) <= 0.02;
    }

    /// A thumb with almost no variation — a black frame, a blank wall, a white
    /// page — matches every other such frame. It is not evidence of anything.
    public static bool Featureless(byte[] g)
    {
        if (g.Length == 0) return true;
        long total = 0;
        foreach (var x in g) total += x;
        var mean = (double)total / g.Length;
        var acc = 0.0;
        foreach (var x in g) acc += (x - mean) * (x - mean);
        var variance = acc / g.Length;
        return Math.Sqrt(variance) < 3;
    }

    public sealed record Group
    {
        public List<int> Members { get; set; } = new();   // indices into the input array
        public int Canonical { get; set; }                // index of the copy to keep
        public string Method { get; set; } = "";          // exact | pixel | similar | single
        public long Wasted { get; set; }                  // bytes recoverable
    }

    /// One tier C candidate and what became of it. Every candidate is kept, so the
    /// Dials pane can show samples and the boundary cases can be put to a person.
    ///
    /// C# cannot have a nested type and a property of the same name, so the Swift
    /// property `outcome` is `OutcomeValue` here; the enum keeps its name.
    public sealed record Pair
    {
        public enum Outcome
        {
            Merged,        // pixels confirmed: one photograph, re-encoded
            Variant,       // same frame, different grade: a person must decide
            Rejected,      // detail diverges: different photographs
            Burst,         // different capture instants: never the same photograph
            Unverifiable,  // no pixels on one side to check against
            YouSame,       // a person said: same photograph
            YouDifferent,  // a person said: different photographs
        }
        public int A { get; init; }               // Item ids (file ids), a < b
        public int B { get; init; }
        public int Distance { get; init; }        // dHash Hamming distance
        public Outcome OutcomeValue { get; init; }
        public double? MaeHi { get; init; }
        public double? MaeLo { get; init; }
    }

    /// The Swift raw string of an outcome, as stored in the `pair` table.
    public static string RawValue(this Pair.Outcome o) => o switch
    {
        Pair.Outcome.Merged => "merged",
        Pair.Outcome.Variant => "variant",
        Pair.Outcome.Rejected => "rejected",
        Pair.Outcome.Burst => "burst",
        Pair.Outcome.Unverifiable => "unverifiable",
        Pair.Outcome.YouSame => "youSame",
        Pair.Outcome.YouDifferent => "youDifferent",
        _ => "",
    };

    public static Pair.Outcome? OutcomeFrom(string? s) => s switch
    {
        "merged" => Pair.Outcome.Merged,
        "variant" => Pair.Outcome.Variant,
        "rejected" => Pair.Outcome.Rejected,
        "burst" => Pair.Outcome.Burst,
        "unverifiable" => Pair.Outcome.Unverifiable,
        "youSame" => Pair.Outcome.YouSame,
        "youDifferent" => Pair.Outcome.YouDifferent,
        _ => null,
    };

    /// A person's verdict on a pair, keyed by the two file ids, smaller first.
    public readonly record struct PairKey
    {
        public int A { get; }
        public int B { get; }
        public PairKey(int x, int y) { A = Math.Min(x, y); B = Math.Max(x, y); }
    }

    public sealed record Report
    {
        public List<Group> Groups { get; set; } = new();
        public List<Pair> Pairs { get; set; } = new();   // every tier C candidate, once per unordered pair
        public int TierA { get; set; } = 0;             // unions made by content hash
        public int TierB { get; set; } = 0;             // unions made by pixel hash
        public int TierC { get; set; } = 0;             // unions made by perceptual distance, verified
        public int TierD { get; set; } = 0;             // unions made by video duration + frames
        public int Separated { get; set; } = 0;         // candidates rejected as different moments (bursts)
        public int Rejected { get; set; } = 0;          // candidates the pixel check threw out
        public int NeedsReview { get; set; } = 0;       // flat but not identical — probably an edit
        public int Unverifiable { get; set; } = 0;      // candidates with no thumb on one side
        public int LongestChain { get; set; } = 0;      // the number that matters for radius safety
        public void Count(Pair.Outcome why)
        {
            switch (why)
            {
                case Pair.Outcome.Burst: Separated += 1; break;
                case Pair.Outcome.Rejected: Rejected += 1; break;
                default: Unverifiable += 1; break;
            }
        }
    }

    /// Most-certain tier first. Each tier only ever *adds* unions, so a later,
    /// weaker tier can never split what a stronger one joined.
    /// `decisions` are verdicts a person gave on boundary pairs: `true` joins the
    /// pair whatever the dials say, `false` stops tier C joining it directly. They
    /// cannot split tiers A and B — byte- or pixel-identical files are one image.
    public static Report Cluster(IReadOnlyList<Item> items, int radius,
                                 Dictionary<PairKey, bool>? decisions = null)
    {
        decisions ??= new Dictionary<PairKey, bool>();
        var ds = new DisjointSet(items.Count);
        var r = new Report { Groups = new() };
        if (items.Count == 0) return r;

        // Tier A — byte-identical copies.
        var bySha = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Sha is not { } s) continue;
            if (bySha.TryGetValue(s, out var j)) { ds.Union(j, i); r.TierA += 1; } else { bySha[s] = i; }
        }

        // Tier B — same image content, different bytes: a re-encode or a metadata
        // rewrite. This is what makes re-exporting a source cheap (INHERITED §3.1).
        // The hash is a 64×64 grey grid, so it also matches two black frames, or a
        // frame and its crop scaled to the same grid: the same guards as tier C
        // apply — different capture instants, a different shape, or nothing to see
        // in the picture, and the pair stays apart (review finding 1).
        var byPixel = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Pixel is not { } p) continue;
            if (byPixel.TryGetValue(p, out var js))
            {
                var joined = false;
                foreach (var j in js)
                {
                    var other = items[j];
                    if (Incompatible(it, other) is { } why) { r.Count(why); continue; }
                    ds.Union(j, i); joined = true; break;
                }
                if (joined) r.TierB += 1;
                js.Add(i);
            }
            else { byPixel[p] = new List<int> { i }; }
        }

        // Tier C — perceptual neighbours within the radius dial, each VERIFIED.
        if (radius > 0)
        {
            var tree = new BKTree();
            for (var i = 0; i < items.Count; i++) { if (items[i].Dhash is { } d) tree.Add(d, i); }
            for (var i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.Dhash is not { } d) continue;
                // j > i: each unordered pair is judged once, and recorded once
                foreach (var j in tree.Query(d, radius: Math.Max(radius, NearRadius)))
                {
                    if (!(j > i)) continue;
                    var other = items[j];
                    var dist = BitOperations.PopCount(d ^ (other.Dhash ?? d));
                    var sameSecond = it.CapturedAt != null && it.CapturedAt == other.CapturedAt;
                    if (dist > radius && !sameSecond) continue;
                    if (ds.Find(i) == ds.Find(j) && dist > radius) continue;   // already one photograph
                    void Record(Pair.Outcome o, (double Hi, double Lo)? mm = null)
                    {
                        r.Pairs.Add(new Pair
                        {
                            A = Math.Min(it.Id, other.Id), B = Math.Max(it.Id, other.Id),
                            Distance = dist, OutcomeValue = o,
                            MaeHi = mm?.Hi, MaeLo = mm?.Lo,
                        });
                    }
                    (double Hi, double Lo)? m = (it.Thumb != null && other.Thumb != null) ? Measure(it.Thumb, other.Thumb) : null;
                    if (decisions.TryGetValue(new PairKey(it.Id, other.Id), out var said))
                    {
                        if (said) { ds.Union(i, j); Record(Pair.Outcome.YouSame, m); } else { Record(Pair.Outcome.YouDifferent, m); }
                        continue;
                    }
                    // The same guards as tier B, before any pixel comparison. Union-find
                    // is transitive: a guard that one tier skips is no guard at all — two
                    // dated black frames stayed apart in tier B and were joined here, each
                    // to an undated blank GIF (review round 2, R1).
                    if (Incompatible(it, other) is { } why) { r.Count(why); Record(why, m); continue; }
                    if (it.Thumb is not { } ta || other.Thumb is not { } tb)
                    {
                        r.Unverifiable += 1; Record(Pair.Outcome.Unverifiable); continue;
                    }
                    switch (Verify(ta, tb))
                    {
                        case Verdict.Confirm when dist <= radius:
                            if (ds.Find(i) != ds.Find(j)) r.TierC += 1;
                            ds.Union(i, j); Record(Pair.Outcome.Merged, m);
                            break;
                        case Verdict.Confirm:
                        case Verdict.Review:
                            r.NeedsReview += 1; Record(Pair.Outcome.Variant, m);   // never merged automatically
                            break;
                        case Verdict.Reject:
                            // Inside the dial and taken in the same second, yet the detail
                            // differs: two frames of a burst — or one shot converted between
                            // formats, which the detail test also fails on real photographs.
                            // The machine cannot tell; the person can at a glance.
                            if (sameSecond && dist <= radius) { r.NeedsReview += 1; Record(Pair.Outcome.Variant, m); }
                            else { r.Rejected += 1; Record(Pair.Outcome.Rejected, m); }
                            break;
                    }
                }
            }
        }
        // A "same" verdict stands even outside the radius: the person looked.
        if (decisions.Count != 0)
        {
            var index = new Dictionary<int, int>();
            for (var i = 0; i < items.Count; i++) index[items[i].Id] = i;
            foreach (var (k, same) in decisions)
            {
                if (!same) continue;
                if (index.TryGetValue(k.A, out var i) && index.TryGetValue(k.B, out var j) && ds.Find(i) != ds.Find(j))
                {
                    ds.Union(i, j);
                    if (!r.Pairs.Any(x => x.A == k.A && x.B == k.B))
                    {
                        r.Pairs.Add(new Pair
                        {
                            A = k.A, B = k.B, Distance = -1, OutcomeValue = Pair.Outcome.YouSame,
                            MaeHi = null, MaeLo = null,
                        });
                    }
                }
            }
        }

        // Materialise components.
        var comps = new Dictionary<int, List<int>>();
        for (var i = 0; i < items.Count; i++)
        {
            var root = ds.Find(i);
            if (!comps.TryGetValue(root, out var l)) comps[root] = l = new List<int>();
            l.Add(i);
        }

        // In the order of each group's first member, never the dictionary's: group
        // order becomes cluster ids, and those break ties further on (audit R2).
        foreach (var members in comps.Values.OrderBy(ms => ms.Count == 0 ? 0 : ms.Min()))
        {
            // Best copy: a whole file before one cut short — whose missing part still
            // counts as pixels (audit D5) — then more pixels, then the one that names
            // its camera, then a first-hand format over a conversion, then the larger file.
            var ranked = members
                .OrderBy(m => items[m].Damaged ? 1 : 0)
                .ThenByDescending(m => items[m].Pixels)
                .ThenBy(m => items[m].HasCamera ? 0 : 1)
                .ThenBy(m => items[m].FirstHand ? 0 : 1)
                .ThenByDescending(m => items[m].Bytes)
                .ThenBy(m => items[m].Id)                      // deterministic tiebreak
                .ToList();
            long wasted = ranked.Skip(1).Sum(m => items[m].Bytes);
            var shas = new HashSet<string>(members.Select(m => items[m].Sha).OfType<string>(), StringComparer.Ordinal);
            var pxs = new HashSet<string>(members.Select(m => items[m].Pixel).OfType<string>(), StringComparer.Ordinal);
            var ids = new HashSet<int>(members.Select(m => items[m].Id));
            var byYou = r.Pairs.Any(x => x.OutcomeValue == Pair.Outcome.YouSame && ids.Contains(x.A) && ids.Contains(x.B));
            var method = members.Count == 1 ? "single"
                : shas.Count == 1 ? "exact"
                : pxs.Count == 1 ? "same image"
                : byYou ? "chosen" : "similar";
            r.Groups.Add(new Group
            {
                Members = ranked, Canonical = ranked[0],
                Method = method, Wasted = wasted,
            });
            r.LongestChain = Math.Max(r.LongestChain, members.Count);
        }
        r.Groups = r.Groups.OrderByDescending(g => g.Wasted).ThenBy(g => g.Members.Count == 0 ? 0 : g.Members.Min()).ToList();
        return r;
    }
}
