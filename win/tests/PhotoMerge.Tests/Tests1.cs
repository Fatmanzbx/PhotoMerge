using System.Text;
using System.Text.Json;

namespace PhotoMerge.Tests;

public static partial class T
{
    // ---------------------------------------------------------------- BK-tree

    public static void TestBKTree()
    {
        Console.WriteLine("\nBK-tree");
        var t = new BKTree();
        t.Add(0b0000, 1);
        t.Add(0b0001, 2);          // distance 1 from the first
        t.Add(0b1111, 3);          // distance 4
        t.Add(0b0000, 4);          // duplicate key, must not collapse the node
        Eq("stores duplicate keys", t.Count, 4);
        EqSet("radius 0 finds both at distance 0", t.Query(0b0000, radius: 0), new[] { 1, 4 });
        EqSet("radius 1 reaches distance 1", t.Query(0b0000, radius: 1), new[] { 1, 2, 4 });
        EqSet("radius 4 reaches everything", t.Query(0b0000, radius: 4), new[] { 1, 2, 3, 4 });
        Eq("hamming is symmetric", BKTree.Distance(0b1010, 0b0101), 4);
    }

    // ---------------------------------------------------------------- cascade

    public static void TestCascade()
    {
        Console.WriteLine("\nidentity cascade");

        // Tier A
        var r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a"), Item(2, sha: "a"), Item(3, sha: "b") }, radius: 0);
        Eq("tier A groups byte-identical", r.Groups.Count, 2);
        Eq("tier A counted", r.TierA, 1);

        // Tier B: same pixels, different bytes — the case that makes re-export cheap
        var t0 = "2021:01:01 10:00:00";
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", capturedAt: t0), Item(2, sha: "b", pixel: "p", capturedAt: t0) }, radius: 0);
        Eq("tier B groups identical pixels", r.Groups.Count, 1);
        // the same grid is not the same photograph when the moments, or the shapes, differ
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", capturedAt: "2021:01:01 10:00:00"),
                                                         Item(2, sha: "b", pixel: "p", capturedAt: "2021:01:02 10:00:00") }, radius: 0);
        Eq("tier B never joins two capture instants", r.Groups.Count, 2);
        Eq("and counts the pair as a burst", r.Separated, 1);
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", w: 400, h: 300, capturedAt: t0),
                                                         Item(2, sha: "b", pixel: "p", w: 300, h: 300, capturedAt: t0) }, radius: 0);
        Eq("tier B never joins a 4:3 frame to a square one", r.Groups.Count, 2);
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", thumb: Detailed(1), capturedAt: t0),
                                                         Item(2, sha: "b", pixel: "p", thumb: Detailed(1), capturedAt: t0) }, radius: 0);
        Eq("a rotated copy (same proportions, either way) still joins", r.Groups.Count, 1);
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p"), Item(2, sha: "b", pixel: "p") }, radius: 0);
        Eq("two blank frames with no dates are not one photograph", r.Groups.Count, 2);
        Eq("and are counted as unverifiable", r.Unverifiable, 1);
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", thumb: Detailed(2)), Item(2, sha: "b", pixel: "p", thumb: Detailed(2)) }, radius: 0);
        Eq("two undated frames with detail in them do join", r.Groups.Count, 1);
        Eq("tier B labels the method", r.Groups[0].Method, "same image");

        // Tier C respects the radius dial, and only merges what verification confirms
        var near = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000, thumb: Detailed(5)), Item(2, sha: "b", dhash: 0b0011, thumb: Detailed(5)) };
        Eq("radius 0 keeps distance-2 apart", Clusterer.Cluster(near, radius: 0).Groups.Count, 2);
        Eq("radius 2 joins them when pixels agree", Clusterer.Cluster(near, radius: 2).Groups.Count, 1);

        // THE regression that matters: a dHash neighbour whose pixels disagree must not
        // be merged. Without this, radius 4 merged 117 unrelated photographs spanning
        // 2016-2026 on a real library.
        var collide = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000, thumb: Detailed(1)),
                                                 Item(2, sha: "b", dhash: 0b0011, thumb: Detailed(2)) };
        var v = Clusterer.Cluster(collide, radius: 4);
        Eq("different photographs are not merged", v.Groups.Count, 2);
        Eq("rejected by the slope test", v.Rejected > 0, true);

        // The three verdicts, which one resolution cannot distinguish. Measured on a
        // real library: all eleven candidates scored under 8 at 16x16, yet nine were
        // different photographs, one was an edit, and only one was a true duplicate.
        Eq("flat and identical  -> confirm", Clusterer.Verify(Flat(100), Flat(100)), Clusterer.Verdict.Confirm);
        Eq("flat and mid        -> review", Clusterer.Verify(Flat(100), Flat(112)), Clusterer.Verdict.Review);
        Eq("rising with detail  -> reject", Clusterer.Verify(Detailed(3), Detailed(4)), Clusterer.Verdict.Reject);

        // A tone grade must never be merged away silently — it is a different picture
        // to look at, however identical its structure (INHERITED §2.22).
        var graded = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000, thumb: Detailed(6)),
                                                Item(2, sha: "b", dhash: 0b0000, thumb: Detailed(6).Select(b => unchecked((byte)(b + 12))).ToArray()) };
        v = Clusterer.Cluster(graded, radius: 4);
        Eq("a colour grade stays separate", v.Groups.Count, 2);
        Eq("and is flagged for review", v.NeedsReview > 0, true);

        // shrink must average, not sample
        Eq("shrink halves the grid", Clusterer.Shrink(Flat(200), 64, 16).Length, 256);
        Eq("shrink preserves a flat value", Clusterer.Shrink(Flat(200), 64, 16)[0], (byte)200);

        // Transitive chaining must not sneak past the gate
        var chain = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000_0000, thumb: Flat(10)),
                                               Item(2, sha: "b", dhash: 0b0000_1111, thumb: Flat(120)),
                                               Item(3, sha: "c", dhash: 0b1111_1111, thumb: Flat(240)) };
        v = Clusterer.Cluster(chain, radius: 4);
        Eq("no transitive chain through unverified pairs", v.Groups.Count, 3);
        Eq("longest chain stays 1", v.LongestChain, 1);

        // A candidate with no thumb cannot be confirmed
        var blind = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000, thumb: NoThumb),
                                               Item(2, sha: "b", dhash: 0b0001, thumb: NoThumb) };
        Eq("unverifiable candidates are not merged", Clusterer.Cluster(blind, radius: 2).Groups.Count, 2);

        // Separation guard: a burst must survive as separate photographs even when
        // the frames look near-identical at 16x16. Nine frames of one scene, minutes
        // apart, were wrongly merged on a real library before this existed.
        var burst = Enumerable.Range(0, 5).Select(n =>
            Item(n + 1, sha: $"s{n}", dhash: 0b0000, thumb: Flat(100),
                 capturedAt: $"2025:07:04 22:23:4{n}")).ToList();
        var bv = Clusterer.Cluster(burst, radius: 4);
        Eq("burst frames stay separate", bv.Groups.Count, 5);
        Eq("separations are counted", bv.Separated > 0, true);

        // ...but genuine copies, which share a capture instant, still merge
        var copies = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000, thumb: Flat(100), capturedAt: "2025:07:04 22:23:40"),
                                                Item(2, sha: "b", dhash: 0b0001, thumb: Flat(100), capturedAt: "2025:07:04 22:23:40") };
        bv = Clusterer.Cluster(copies, radius: 4);
        Eq("copies sharing an instant still merge", bv.Groups.Count, 1);

        // a missing capture time must not block a merge
        var oneUndated = new List<Clusterer.Item> { Item(1, sha: "a", dhash: 0b0000, thumb: Detailed(7), capturedAt: "2025:07:04 22:23:40"),
                                                    Item(2, sha: "b", dhash: 0b0001, thumb: Detailed(7), capturedAt: null) };
        Eq("missing date falls through to pixels", Clusterer.Cluster(oneUndated, radius: 4).Groups.Count, 1);

        // The guards hold across tiers: two dated black frames must not be chained
        // together through an undated blank frame that tier C would join to each.
        var blanks = new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", dhash: 0b0000, capturedAt: "2021:01:01 10:00:00"),
                                                Item(2, sha: "b", pixel: "q", dhash: 0b0001, capturedAt: null),
                                                Item(3, sha: "c", pixel: "p", dhash: 0b0000, capturedAt: "2021:01:02 10:00:00") };
        var bl = Clusterer.Cluster(blanks, radius: 4);
        Eq("blank frames never chain two moments together", bl.Groups.Count, 3);
        Check("and a blank pair is unverifiable, not an edit to review", bl.NeedsReview == 0 && bl.Unverifiable > 0);

        // MAE itself
        Eq("mae of identical thumbs", Clusterer.Mae(Flat(100), Flat(100)), 0.0);
        Eq("mae of 100 vs 108", Clusterer.Mae(Flat(100), Flat(108)), 8.0);
        Eq("mae rejects mismatched sizes", Clusterer.Mae(new byte[] { 1, 2 }, new byte[] { 1, 2, 3 }), 255.0);

        // Best copy: more pixels wins over larger file
        r = Clusterer.Cluster(new List<Clusterer.Item> { Item(1, sha: "a", pixel: "p", bytes: 9_000, w: 100, h: 100, capturedAt: t0),
                                                         Item(2, sha: "b", pixel: "p", bytes: 1_000, w: 400, h: 400, capturedAt: t0) }, radius: 0);
        Eq("keeps the larger resolution", r.Groups[0].Members[r.Groups[0].Canonical == 0 ? 0 : 0], 1);
        Check("canonical is the 400x400 copy", r.Groups[0].Canonical == 1);
        Eq("wasted counts only the losers", (long)r.Groups[0].Wasted, 9_000L);

        // Determinism: identical on every criterion must still order stably
        var tie = new List<Clusterer.Item> { Item(7, sha: "x", pixel: "p", capturedAt: t0), Item(3, sha: "y", pixel: "p", capturedAt: t0) };
        var reversed = Enumerable.Reverse(tie).ToList();
        var a = Clusterer.Cluster(tie, radius: 0).Groups[0].Members;
        var b = Clusterer.Cluster(reversed, radius: 0).Groups[0].Members;
        Eq("tie-break is deterministic", a.Select(i => tie[i].Id).First(), b.Select(i => reversed[i].Id).First());

        // Empty input must not crash
        // groups that tie on bytes come out in the order of their first member, so the
        // cluster ids made from them are the same on every run (audit R2)
        var ties = Enumerable.Range(0, 40).Select(i => new Clusterer.Item { Id = i + 1, Sha = $"t{i}", Pixel = null, Dhash = null, Bytes = 5, Width = 4, Height = 3 }).ToList();
        EqSeq("tied groups keep input order", Clusterer.Cluster(ties, radius: 4).Groups.Select(g => g.Members[0]), Enumerable.Range(0, 40));
        Eq("empty input", Clusterer.Cluster(new List<Clusterer.Item>(), radius: 4).Groups.Count, 0);
    }

    // ---------------------------------------------------------------- video, tier D

    public static void TestVideo()
    {
        Console.WriteLine("\nvideo, tier D");

        var f = new List<ulong> { 0x0f0f_0f0f, 0x3333_3333, 0xaaaa_aaaa };
        Eq("same duration + frames is one recording",
           Clusterer.SameRecording(Vid(1, 12.00, f), Vid(2, 12.05, f)), true);
        Eq("duration beyond tolerance is not",
           Clusterer.SameRecording(Vid(1, 12.0, f), Vid(2, 13.0, f)), false);
        Eq("same duration, different frames is not",
           Clusterer.SameRecording(Vid(1, 12.0, f), Vid(2, 12.0, new ulong[] { 1, 2, 3 })), false);
        Eq("no frames means no claim",
           Clusterer.SameRecording(Vid(1, 12.0, new ulong[0]), Vid(2, 12.0, new ulong[0])), false);

        // a re-encode: duration rounds slightly differently, frames shift a bit
        var shifted = f.Select(x => x ^ 0b11UL).ToList();        // 2 bits per frame, inside the tolerance
        Eq("a re-encode still matches", Clusterer.SameRecording(Vid(1, 12.0, f), Vid(2, 12.1, shifted)), true);

        // Two different files that look like one recording are put to the person, never
        // joined on three frames' word (audit D4, and the owner's rule: to review).
        var r = Clusterer.ClusterVideos(new List<Clusterer.Video> { Vid(1, 12.0, f, bytes: 9000), Vid(2, 12.05, f, bytes: 4000) });
        Eq("look-alike clips are not joined by the machine", r.Groups.Count, 2);
        EqSeq("the pair is put to the person", r.Pairs.Select(p => p.OutcomeValue), new[] { Clusterer.Pair.Outcome.Variant });
        Eq("and counted", r.NeedsReview, 1);
        r = Clusterer.ClusterVideos(new List<Clusterer.Video> { Vid(1, 12.0, f, bytes: 9000), Vid(2, 12.05, f, bytes: 4000) },
                                    decisions: new Dictionary<Clusterer.PairKey, bool> { [new Clusterer.PairKey(1, 2)] = true });
        Eq("said to be one recording, they group", r.Groups.Count, 1);
        Eq("tier D counted", r.TierD, 1);
        Eq("the larger file is kept", r.Groups[0].Canonical, 0);
        Eq("wasted is the loser only", (long)r.Groups[0].Wasted, 4000L);
        r = Clusterer.ClusterVideos(new List<Clusterer.Video> { Vid(1, 12.0, f), Vid(2, 12.05, f) },
                                    decisions: new Dictionary<Clusterer.PairKey, bool> { [new Clusterer.PairKey(1, 2)] = false });
        Eq("said to be different, they stay apart", r.Groups.Count, 2);
        EqSeq("and the verdict is remembered", r.Pairs.Select(p => p.OutcomeValue), new[] { Clusterer.Pair.Outcome.YouDifferent });
        var x = Vid(1, 12.0, f, bytes: 9000); var y = Vid(2, 12.0, f, bytes: 9000);
        x.Sha = "same"; y.Sha = "same";
        r = Clusterer.ClusterVideos(new List<Clusterer.Video> { x, y });
        Eq("byte-identical clips are one recording without asking", r.Groups.Count, 1);
        Eq("with nothing to review", r.Pairs.Count, 0);

        // the separation guard applies to video too
        r = Clusterer.ClusterVideos(new List<Clusterer.Video> { Vid(1, 12.0, f, at: "2022:01:01 10:00:00"),
                                                                Vid(2, 12.0, f, at: "2022:01:01 10:00:05") });
        Eq("clips recorded at different instants stay apart", r.Groups.Count, 2);
        Eq("separation counted", r.Separated > 0, true);

        // two unrelated clips of the same length must not merge
        r = Clusterer.ClusterVideos(new List<Clusterer.Video> { Vid(1, 30.0, f), Vid(2, 30.0, new ulong[] { 0xffff, 0x0000, 0xf0f0 }) });
        Eq("same length, different content stays apart", r.Groups.Count, 2);

        Eq("ISO-6709 parsed", VideoExtractor.ParseISO6709("+37.7858-122.4064+010.000/")?.Item1 ?? 0, 37.7858);
        Eq("null island rejected", VideoExtractor.ParseISO6709("+00.0000+000.0000/") == null, true);
        EqSeq("frame pack round trip", VideoExtractor.Unpack(VideoExtractor.Pack(f)), f);
    }

    // ---------------------------------------------------------------- resolver

    public static void TestResolver()
    {
        Console.WriteLine("\nresolver");

        // parsing and civil-date arithmetic
        Eq("parses a capture time", Resolver.Parse("2021:03:07 14:22:31")?.Mo, 3);
        Eq("rejects rubbish", Resolver.Parse("not a date") == null, true);
        Eq("day number is monotonic",
           Resolver.DayNumber("2021:03:08 00:00:00").Value - Resolver.DayNumber("2021:03:07 00:00:00").Value, 1);
        Eq("epoch 1970", Resolver.Epoch("1970:01:01 00:00:00", "+00:00"), 0.0);
        Eq("offset parsing +08:00", Resolver.OffsetSeconds("+08:00"), 28800.0);
        Eq("offset parsing -05:30", Resolver.OffsetSeconds("-05:30"), -19800.0);
        Eq("offset round trip", Resolver.OffsetString(28800), "+08:00");
        Eq("offset round trip negative", Resolver.OffsetString(-19800), "-05:30");

        // INHERITED §2.6 — a capture time can only be wrong LATE, so earliest wins
        var (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1,
            Claim("2021:03:07 14:22:31"), Claim("2023:09:01 10:00:00")) });
        Eq("earliest plausible claim wins", r[0].LocalTime, "2021:03:07 14:22:31");

        // two copies with the same clock, only one saying its offset: the order they were
        // read in must not decide whether the offset is kept (audit R3)
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, Claim("2021:03:07 14:22:31"), Claim("2021:03:07 14:22:31", off: "+09:00")) });
        Eq("an offset on the second copy is kept", r[0].UtcOffset, "+09:00");
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, Claim("2021:03:07 14:22:31", off: "+09:00"), Claim("2021:03:07 14:22:31")) });
        Eq("as it is on the first", r[0].UtcOffset, "+09:00");

        // implausible dates are rejected, not merely ranked low
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, Claim("1975:01:01 00:00:00"), Claim("2021:03:07 14:22:31")) });
        Eq("pre-1990 claim rejected", r[0].LocalTime, "2021:03:07 14:22:31");

        // mtime is a last resort and says so
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, Claim(null, mtime: 1_600_000_000)) });
        Eq("falls back to mtime", r[0].TimeSource, "mtime (unreliable)");

        // INHERITED §2.5 — a timestamp shared by very many files is an export artifact
        var batch = Enumerable.Range(1, 30).Select(i => Input(i, Claim("2018:12:30 07:05:00"))).ToList();
        var (br, bs) = Resolver.Resolve(batch);
        Eq("batch timestamps downgraded", bs.BatchDowngraded > 0, true);
        Eq("and so nothing is dated by them", br.All(x => x.TimeSource != "exif"), true);

        // place: same day, same place
        var day = new List<Resolver.Input> { Input(1, Claim("2022:08:16 09:00:00", off: "-06:00", lat: 44.47, lon: -110.72)),
                                             Input(2, Claim("2022:08:16 10:00:00", off: "-06:00", lat: 44.48, lon: -110.73)),
                                             Input(3, Claim("2022:08:16 11:00:00", off: "-06:00")) };
        var (dr, ds) = Resolver.Resolve(day);
        Eq("unlocated photo inherits the day's place", dr[2].PlaceSource, "same day, same place");
        Eq("and the centre is near the fixes", Math.Abs(dr[2].Lat.Value - 44.475) < 0.02, true);
        Eq("measured fixes counted", ds.PlaceMeasured, 2);

        // ...but a day that spans too far must DECLINE, not average
        var travel = new List<Resolver.Input> { Input(1, Claim("2022:08:16 09:00:00", off: "-06:00", lat: 44.47, lon: -110.72)),
                                                Input(2, Claim("2022:08:16 21:00:00", off: "-06:00", lat: 40.76, lon: -111.89)),
                                                Input(3, Claim("2022:08:16 15:00:00", off: "-06:00")) };
        (dr, ds) = Resolver.Resolve(travel);
        Eq("a travel day is declined, not averaged", dr[2].PlaceSource == "same day, same place", false);
        // a file dated only by its copy date shares no day with anything: no place, no zone from neighbours
        var copied = Resolver.Resolve(new List<Resolver.Input> {
            Input(1, Claim("2019:07:14 10:00:00", off: "+08:00", lat: 48.8583, lon: 2.3511)),
            Input(2, Claim("2019:07:14 11:00:00", off: "+08:00", lat: 48.8590, lon: 2.3500)),
            Input(3, Claim(null, mtime: Resolver.Epoch("2019:07:14 12:00:00", "+00:00").Value)) }).Out;
        Eq("a copy date is marked as such", copied[2].TimeSource, "mtime (unreliable)");
        Eq("it takes no place from the day it was copied", copied[2].PlaceSource, "none");
        Eq("nor a zone from its neighbours", copied[2].ZoneSource, "none");
        // centres on the sphere: a day either side of the antimeridian
        var c180 = Resolver.SphericalCentre(new List<(double, double)> { (0, 179.5), (0, -179.5) });
        Check("a centre straddling 180° stays there, not at 0°", Math.Abs(Math.Abs(c180.Item2) - 180) < 0.01);
        Eq("decline is counted", ds.DeclinedDaySpansTooFar > 0, true);

        // zone: only a MEASURED fix may certify one (INHERITED §2.16)
        var zoned = new List<Resolver.Input> { Input(1, Claim("2017:07:11 12:00:00", off: "+08:00", lat: 1.29, lon: 103.85)),
                                               Input(2, Claim("2017:07:11 13:00:00", lat: 1.30, lon: 103.86)) };
        var (zr, zs) = Resolver.Resolve(zoned);
        Eq("zone learned from a nearby photo's own tag", zr[1].UtcOffset, "+08:00");
        Eq("and attributed honestly", zr[1].ZoneSource, "from a nearby photo's own offset");
        Eq("counted", zs.ZoneFromPlace, 1);

        // a wall clock only becomes an instant once its zone is known
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, Claim("2021:03:07 14:22:31")) });
        Eq("no zone means no instant", r[0].Instant == null, true);
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, Claim("2021:03:07 14:22:31", off: "+08:00")) });
        Eq("with a zone, an instant exists", r[0].Instant != null, true);

        Eq("day label round trip", Resolver.DayLabel(Resolver.DayNumber("2021:03:07 00:00:00").Value), "7 Mar 2021");
        Eq("day label handles January", Resolver.DayLabel(Resolver.DayNumber("2020:01:01 00:00:00").Value), "1 Jan 2020");

        // haversine sanity
        Check("haversine: Singapore to Kuala Lumpur ~316 km",
              Math.Abs(Resolver.HaversineKM(1.29, 103.85, 3.139, 101.687) - 316) < 10);
    }

    // ---------------------------------------------------------------- ballot

    public static void TestBallot()
    {
        Console.WriteLine("\nthe timezone ballot");

        Eq("epoch-ms filename recognised",
           Ballot.EpochMillisFromName("mmexport1500000000000.jpg"), 1500000000000.0);
        Eq("a short number is not an epoch",
           Ballot.EpochMillisFromName("IMG_2207.JPG") == null, true);
        Eq("candidates include the half-hour zones",
           Ballot.Candidates.Contains(5.5 * 3600), true);
        Eq("candidates exclude invented ones",
           Ballot.Candidates.Contains(1.25 * 3600), false);

        // no signals at all ⇒ no ballot. Silence, not a guess.
        var ctx = new Ballot.Context { Day = 18000, Photos = new List<Ballot.Photo>() };
        Eq("nothing to go on means no candidates", Ballot.Rank(ctx).Ranked.Count == 0, true);

        // a neighbouring day is strong evidence when it is close
        ctx = new Ballot.Context
        {
            Day = 18000,
            Photos = Enumerable.Range(0, 5).Select(i => new Ballot.Photo { SecondsOfDay = 36000 + i * 600, Ev = null, EpochMillisName = null }).ToList(),
            NeighbourOffset = 8 * 3600, NeighbourGapDays = 1,
        };
        var r = Ballot.Rank(ctx);
        Eq("the neighbour's zone leads", r.Ranked.FirstOrDefault()?.OffsetString, "+08:00");

        // the daylight curve alone, with a longitude and no other evidence.
        // At 116.4°E solar noon is at UTC 12 − 116.4/15 = 04:13.
        // Photographed light peaking at 12:15 local therefore implies about +08:00.
        var peak = 12.25;
        var evs = Enumerable.Range(0, 9).Select(i =>
        {
            var h = peak - 4 + (double)i;                       // 08:15 … 16:15
            var ev = 14 - Math.Abs(h - peak) * 1.5;             // brightest at the peak
            return new Ballot.Photo { SecondsOfDay = (int)(h * 3600), Ev = ev, EpochMillisName = null };
        }).ToList();
        ctx = new Ballot.Context { Day = 18000, Photos = evs, Longitude = 116.4 };
        r = Ballot.Rank(ctx);
        // Daylight is a veto, not a pointer: back-testing 1,354 days showed that as a
        // ranking signal it was worse than nothing, because the centre of a day's
        // photography sits well after solar noon. It must still rule out the far side
        // of the world, and it must refuse to name an hour.
        Check("daylight keeps the right offset in contention",
              r.Ranked.Any(x => Math.Abs(x.Offset - 8 * 3600) <= 3600));
        Check("daylight rules out the far side of the world",
              Ballot.Rank(ctx).Ranked.All(x => Math.Abs(x.Offset - 8 * 3600) < 10 * 3600));
        Check("daylight alone cannot name the hour", r.Indistinguishable);
        Check("and it says how it got there",
              r.Signals.Any(s => s.StartsWith("Daylight", StringComparison.Ordinal)));

        // a filename with an absolute instant beats everything
        // 1500000000000 ms is 02:40:00 UTC, so a +08:00 clock reads 10:40:00.
        var ms = 1_500_000_000_000.0;
        ctx = new Ballot.Context
        {
            Day = 17361,
            Photos = new List<Ballot.Photo> { new Ballot.Photo { SecondsOfDay = 10 * 3600 + 40 * 60,
                                                                 Ev = null, EpochMillisName = ms } },
            NeighbourOffset = -5 * 3600, NeighbourGapDays = 1,
        };
        r = Ballot.Rank(ctx);
        Eq("an absolute filename pins the offset", r.Ranked.FirstOrDefault()?.OffsetString, "+08:00");
        // ...and when a neighbouring day flatly contradicts it, that is a conflict the
        // user should see, not something to resolve silently.
        Check("a contradicted filename is flagged as indistinguishable", r.Indistinguishable);

        // REFUSAL: two candidates that cannot be separated must not be offered
        ctx = new Ballot.Context
        {
            Day = 18000,
            Photos = Enumerable.Range(0, 5).Select(i => new Ballot.Photo { SecondsOfDay = 36000 + i * 600, Ev = null, EpochMillisName = null }).ToList(),
            NeighbourOffset = 8 * 3600, NeighbourGapDays = 14,
        };
        r = Ballot.Rank(ctx);
        Check("a fortnight-old neighbour is weak evidence", r.Margin < 0.2);

        // the floor: a best score below it is not offered at all
        var saved = Ballot.ConfidenceFloor;
        Ballot.ConfidenceFloor = 0.99;
        Eq("below the confidence floor, the ballot refuses", Ballot.Rank(ctx).Usable, false);
        Ballot.ConfidenceFloor = saved;

        // ---- the ballot inside the resolver, end to end
        // Two days from one camera: the first tagged, the second bare. The second
        // should surface as a ballot, and picking should settle it.
        Resolver.Input Day(int n, string time, string? offset, double? lat = null, double? lon = null)
        {
            return new Resolver.Input
            {
                ClusterID = n,
                Claims = new List<Resolver.Claim> { new Resolver.Claim {
                    CapturedAt = time, UtcOffset = offset, Lat = lat, Lon = lon, Mtime = 0,
                    Model = "X100V" } },
            };
        }
        // Eight days apart: past the resolver's two-day neighbour rule, but inside the
        // fortnight a ballot signal will look across. Only a ballot is left.
        var inputs = Enumerable.Range(0, 4).Select(i => Day(i, $"2021:03:0{i + 1} 12:00:00", "+08:00", 31.2, 121.5)).ToList();
        inputs.AddRange(Enumerable.Range(0, 4).Select(i => Day(10 + i, $"2021:03:1{i + 2} 1{i}:00:00", null)));
        var (res, st) = Resolver.Resolve(inputs);
        var bs = Resolver.Ballots(inputs, res);
        Check("an unzoned day becomes a ballot", bs.Count != 0);
        Eq("only the unzoned days are balloted",
           bs.All(b => res.Any(x => Resolver.DayNumber(x.LocalTime) == b.Day && x.UtcOffset == null)),
           true);
        Check("the ballot explains itself", bs.FirstOrDefault()?.Ballot.Signals.Count == 0 == false);
        Check("the ballot is dated in words", bs.FirstOrDefault()?.DateLabel.Contains("Mar") == true);
        Check("the ballot names its evidence",
              bs.FirstOrDefault()?.Ballot.Signals.Any(s => s.StartsWith("Neighbouring day", StringComparison.Ordinal)) == true);
        // A neighbour and a camera habit agree on the hour but cannot rule out the hour
        // either side, so the ballot says so rather than picking (INHERITED §2.20).
        Check("one hour either side cannot be separated", bs.FirstOrDefault()?.Ballot.Indistinguishable == true);
        // Every offered offset sits within an hour of the neighbour's. Note that
        // +08:45 (Eucla) outranks +09:00 — the real candidate list is not the integers.
        Check("every offered offset is within an hour of the evidence",
              bs.FirstOrDefault()?.Ballot.Ranked.All(x => Math.Abs(x.Offset - 8 * 3600) <= 3600) == true);
        Eq("the best offered offset is the neighbour's",
           bs.FirstOrDefault()?.Ballot.Ranked.FirstOrDefault()?.OffsetString, "+08:00");

        // picking one settles that day, and nothing else
        if (bs.FirstOrDefault() is { } target)
        {
            (res, st) = Resolver.Resolve(inputs, picks: new Dictionary<int, string> { [target.Day] = "+09:00" });
            var onThatDay = res.Where(x => Resolver.DayNumber(x.LocalTime) == target.Day).ToList();
            Check("the chosen day is zoned", onThatDay.All(x => x.UtcOffset == "+09:00"));
            Eq("and says who chose it", onThatDay.FirstOrDefault()?.ZoneSource, "you chose it");
            Check("the choice is counted", st.ZoneFromYou == onThatDay.Count);
            Check("a chosen day becomes an instant", onThatDay.FirstOrDefault()?.Instant != null);
            // and it no longer appears on the ballot
            Check("a settled day leaves the ballot",
                  !Resolver.Ballots(inputs, res).Any(x => x.Day == target.Day));
        }

        // a day dated only from the filesystem is not balloted: the date is not a date
        var mtimeOnly = new List<Resolver.Input> { new Resolver.Input { ClusterID = 99, Claims = new List<Resolver.Claim> { new Resolver.Claim {
            CapturedAt = null, UtcOffset = null, Lat = null, Lon = null, Mtime = 1_600_000_000 } } } };
        var withMtime = inputs.Concat(mtimeOnly).ToList();
        var (mr, _) = Resolver.Resolve(withMtime);
        var mtimeRow = mr.FirstOrDefault(x => x.ClusterID == 99);
        int? mtimeDay = mtimeRow == null ? null : Resolver.DayNumber(mtimeRow.LocalTime);
        Check("a filesystem-dated day is not put to a vote",
              !Resolver.Ballots(withMtime, mr).Any(x => (int?)x.Day == mtimeDay));

        // a pick must never overrule what the file itself recorded
        var tagged = new List<Resolver.Input> { Day(0, "2021:03:01 12:00:00", "+08:00", 31.2, 121.5) };
        var d0 = Resolver.DayNumber("2021:03:01 12:00:00").Value;
        var (kept, _) = Resolver.Resolve(tagged, picks: new Dictionary<int, string> { [d0] = "-05:00" });
        Eq("a pick does not overrule the file's own offset", kept.FirstOrDefault()?.UtcOffset, "+08:00");
    }

    // ---------------------------------------------------------------- sniff

    /// `FileManager.enumerator(at:)`: everything under `root`, hidden files included.
    private static IEnumerable<string> Walk(string root)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        try { return Directory.EnumerateFiles(root, "*", opts); }
        catch { return Array.Empty<string>(); }
    }

    public static void TestSniff(string root)
    {
        Console.WriteLine("\nmagic-byte typing (INHERITED §2.2)");
        var seen = new Dictionary<string, int>();
        var mismatch = new List<(string, string, string)>();
        var n = 0;
        var expectedByExt = new Dictionary<string, string>
        {
            ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg",
            ["png"] = "image/png", ["heic"] = "image/heic",
            ["mov"] = "video/mp4", ["mp4"] = "video/mp4",
        };
        foreach (var u in Walk(root))
        {
            if (Sniff.SniffValue(u) is not { } r) continue;
            seen[r.Mime] = seen.GetValueOrDefault(r.Mime) + 1;
            // does the extension agree with the bytes?
            var ext = Paths.Ext(u).ToLowerInvariant();
            if (expectedByExt.TryGetValue(ext, out var expected) && expected != r.Mime) mismatch.Add((Paths.FileName(u), ext, r.Mime));
            n += 1;
            if (n >= 3000) break;
        }
        Check($"typed {n} real files", n > 0);
        foreach (var (m, c) in seen.OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value))) Console.WriteLine($"        {c}\t{m}");
        Check($"extension disagreements: {mismatch.Count}", true);
        foreach (var m in mismatch.Take(5)) Console.WriteLine($"        {m.Item1}: .{m.Item2} but bytes say {m.Item3}");
    }

    // ---------------------------------------------------------------- extract

    public static void TestExtract(string root)
    {
        Console.WriteLine("\nextraction on real files");
        var urls = new List<string>();
        foreach (var u in Walk(root))
        {
            if (Sniff.SniffValue(u) is { } r && r.Kind == Sniff.Kind.Image) urls.Add(u);
            if (urls.Count >= 200) break;
        }
        if (urls.Count == 0) { Check("found images", false); return; }

        int withDate = 0, withGPS = 0, withHash = 0;
        var hashes = new Dictionary<string, int>();
        foreach (var u in urls)
        {
            if (Extractor.Extract(u, isImage: true) is not { } f) continue;
            if (f.CapturedAt != null) withDate += 1;
            if (f.Lat != null) withGPS += 1;
            if (f.PixelHash is { } p) { withHash += 1; hashes[p] = hashes.GetValueOrDefault(p) + 1; }
        }
        Check($"extracted {urls.Count} images", withHash == urls.Count,
              $"only {withHash} produced a pixel hash");
        Console.WriteLine($"        dated: {withDate}/{urls.Count}   located: {withGPS}/{urls.Count}");
        var collisions = hashes.Values.Count(v => v > 1);
        Console.WriteLine($"        pixel-hash groups with >1 member: {collisions}");

        // determinism: the same file must hash the same twice
        if (urls.Count > 0 &&
            Extractor.Extract(urls[0], isImage: true) is { } a &&
            Extractor.Extract(urls[0], isImage: true) is { } b)
        {
            Eq("pixel hash is deterministic", a.PixelHash, b.PixelHash);
            Eq("dhash is deterministic", a.Dhash64, b.Dhash64);
            Eq("sha256 is deterministic", a.Sha256, b.Sha256);
        }
    }

    // ---------------------------------------------------------------- catalog

    public static void TestCatalog()
    {
        Console.WriteLine("\ncatalog");
        var dir = Path.Combine(Path.GetTempPath(), $"pm-test-{Guid.NewGuid()}");
        var tmp = Paths.Join(dir, "catalog.sqlite");
        var c = OpenCatalog(tmp);
        if (c == null) { Check("opens", false); return; }
        Check("opens and migrates", true);
        // only a string in a table: nothing here touches the disk
        var x = Paths.Join(Path.GetTempPath(), "x");
        var y = Paths.Join(Path.GetTempPath(), "y");
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,?);");
            st.Bind(1, x).Bind(2, 1.0).Done();
        });
        Eq("insert + read back", c.ScalarInt("SELECT COUNT(*) FROM source;"), 1);
        Eq("last rowid", c.LastInsertRowID > 0, true);
        // rollback on error must leave nothing behind
        c.TryTransaction(() =>
        {
            using (var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,?);"))
                st.Bind(1, y).Bind(2, 1.0).Done();
            throw new CatalogException("deliberate");
        });
        Eq("transaction rolls back on throw", c.ScalarInt("SELECT COUNT(*) FROM source;"), 1);
        c.Dispose();
        RemoveDir(dir);
    }

    // ---------------------------------------------------------------- pipeline

    /// `try? Pipeline.cluster(c, radius:)`.
    private static Pipeline.ClusterReport? TryCluster(Catalog c, int radius)
    {
        try { return Pipeline.Cluster(c, radius: radius); } catch { return null; }
    }

    /// `try? Pipeline.resolve(c)`.
    private static Pipeline.Resolution? TryResolve(Catalog c)
    {
        try { return Pipeline.Resolve(c); } catch { return null; }
    }

    /// The stages the *app* runs, against a real SQLite catalog. This exists because the
    /// app once ran its own unverified copy of tier C while every other test here ran
    /// `Clusterer` — so the cascade was green and the product merged unrelated photos.
    public static void TestPipeline()
    {
        Console.WriteLine("\nthe pipeline the app runs");
        var dir = Path.Combine(Path.GetTempPath(), $"pm-pipe-{Guid.NewGuid()}");
        var tmp = Paths.Join(dir, "catalog.sqlite");
        var c = OpenCatalog(tmp);
        if (c == null) { Check("opens", false); return; }
        try { PipelineBody(c); }
        finally { c.Dispose(); RemoveDir(dir); }
    }

    private static void PipelineBody(Catalog c)
    {
        // four images, one dHash, one instant: only the pixels can tell them apart
        //   1, 2  the same photograph, re-encoded (2 is smaller)
        //   3     a different photograph that happens to share a dHash
        //   4     a burst frame: same pixels as 1, but a second later
        var same = Detailed(7);
        var reencoded = (byte[])same.Clone();
        for (var i = 0; i < reencoded.Length; i += 97) reencoded[i] = unchecked((byte)(reencoded[i] + 1));
        var rows = new List<(int, byte[], string, int)>
        {
            (1, same,        "2021:05:01 10:00:00", 5000),
            (2, reencoded,   "2021:05:01 10:00:00", 3000),
            (3, Detailed(8), "2021:05:01 10:00:00", 4000),
            (4, same,        "2021:05:01 10:00:01", 4500),
        };
        c.TryTransaction(() =>
        {
            using (var s0 = c.Prepare("INSERT INTO source(id, path, added_at) VALUES(1,'/x',0);"))
                s0.Done();
            using var st = c.Prepare("""
                INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256,
                                 dhash64, width, height, thumb, captured_at, utc_offset, state)
                VALUES(?,1,?,?,?,0,'image',?,?,100,100,?,?,'+08:00','extracted');
                """);
            foreach (var (id, thumb, t, size) in rows)
            {
                st.Bind(1, id).Bind(2, $"/x/{id}.jpg").Bind(3, $"{id}.jpg").Bind(4, size)
                  .Bind(5, $"sha{id}").Bind(6, (ulong?)0xABCD).Bind(7, thumb).Bind(8, t);
                st.Done(); st.Reset();
            }
        });
        if (TryCluster(c, 4) is not { } rep) { Check("clusters", false); return; }
        Eq("re-encoded copies merge; the rest stand alone", rep.Assets, 3);
        Eq("exactly one duplicate", rep.Duplicates, 1);
        Eq("the duplicate is the smaller re-encode",
           c.ScalarInt("SELECT file_id FROM member WHERE role='duplicate';"), 2);
        Eq("a different photograph with the same dHash is not merged",
           c.ScalarInt("SELECT COUNT(*) FROM member m1 JOIN member m2 ON m1.cluster_id=m2.cluster_id WHERE m1.file_id=1 AND m2.file_id=3;"), 0);
        Eq("a burst frame a second later is not merged",
           c.ScalarInt("SELECT COUNT(*) FROM member m1 JOIN member m2 ON m1.cluster_id=m2.cluster_id WHERE m1.file_id=1 AND m2.file_id=4;"), 0);

        // every candidate is recorded, once, with what became of it
        string? Outcome(int a, int b)
        {
            using var st = c.TryPrepare("SELECT outcome FROM pair WHERE a=? AND b=?;");
            if (st == null) return null;
            st.Bind(1, a).Bind(2, b);
            return st.Step() ? st.Text(0) : null;
        }
        Eq("the re-encode is recorded as merged", Outcome(1, 2), "merged");
        // same second, same dHash, different detail: a burst frame or a format conversion —
        // the machine cannot tell, so it asks (real photographs, Dec 2026)
        Eq("the same-second look-alike is put to the person", Outcome(1, 3), "variant");
        Eq("the burst frame is recorded as a burst", Outcome(1, 4), "burst");
        Eq("each pair once", c.ScalarInt("SELECT COUNT(*) FROM pair;"), 6);

        // the radius preview, over the same items the real run groups
        var pv = Preview.Radii(Pipeline.ImageItems(c), new List<int> { 0, 4 });
        Eq("radius 0 merges nothing by perceptual distance", pv.Rows[0].Merged, 0);
        Eq("radius 4 merges the re-encode", pv.Rows[1].Merged, 1);
        EqSeq("and shows it first among the samples",
              pv.Samples.GetValueOrDefault(4)?.Take(1).Select(p => new List<int> { p.A, p.B }).FirstOrDefault(),
              new List<int> { 1, 2 });
        Eq("the preview matches the real run", pv.Rows[1].Duplicates, rep.Duplicates);
        Eq("previewing wrote nothing", c.ScalarInt("SELECT COUNT(*) FROM pair WHERE outcome='merged';"), 1);

        // re-running replaces rather than accumulates
        TryCluster(c, 4);
        Eq("re-running the stage is idempotent", c.ScalarInt("SELECT COUNT(*) FROM cluster;"), 3);

        // choosing the other copy
        Pipeline.Keep(c, 2, siblings: new List<int> { 1, 2 });
        TryCluster(c, 4);
        Eq("the chosen copy is kept", c.ScalarInt("SELECT file_id FROM member WHERE role='canonical' AND file_id IN (1,2);"), 2);
        Eq("the larger one becomes the duplicate", c.ScalarInt("SELECT file_id FROM member WHERE role='duplicate';"), 1);
        Eq("what is recoverable follows the choice",
           c.ScalarInt("SELECT wasted FROM cluster JOIN member ON member.cluster_id=cluster.id WHERE file_id=2;"), 5000);
        Eq("and the reason says who chose",
           c.ScalarInt("SELECT COUNT(*) FROM member WHERE file_id=2 AND reason='kept: you chose this copy';"), 1);
        Pipeline.Keep(c, 1, siblings: new List<int> { 1, 2 });
        Eq("one keeper per group", c.ScalarInt("SELECT COUNT(*) FROM keeper;"), 1);
        Pipeline.Keep(c, null, siblings: new List<int> { 1, 2 });
        TryCluster(c, 4);
        Eq("clearing the choice restores the ranking",
           c.ScalarInt("SELECT file_id FROM member WHERE role='canonical' AND file_id IN (1,2);"), 1);

        // stored dials round-trip, and the resolve that the app runs uses them
        Eq("no stored dials means defaults", Pipeline.Params(c), new Resolver.Params());
        var tuned = new Resolver.Params(); tuned.TravelMinutes = 15; tuned.DayRadiusKM = 5;
        Pipeline.SetParams(c, tuned);
        Eq("stored dials read back", Pipeline.Params(c), tuned);
        Pipeline.SetRadius(c, 6);
        Eq("stored radius reads back", Pipeline.Radius(c), 6);
        Pipeline.SetParams(c, new Resolver.Params()); Pipeline.SetRadius(c, 4);

        // resolve writes one row per asset and honours a choice
        if (TryResolve(c) is not { } res) { Check("resolves", false); return; }
        Eq("one resolution per asset", res.Resolved.Count, 3);
        Eq("offsets read off the files", c.ScalarInt("SELECT COUNT(*) FROM resolution WHERE zone_source='tag';"), 3);

        // ---- decisions, read back from the same catalog
        var cid = c.ScalarInt("SELECT cluster_id FROM member WHERE file_id = 1;");
        if (Decisions.Load(c, cluster: cid) is not { } asset) { Check("decision loads", false); return; }
        Eq("the asset carries both copies", asset.Files.Count, 2);
        Eq("the kept copy comes first", asset.Canonical?.Id, 1);
        var steps = Decisions.Explain(asset);
        EqSeq("four questions answered", steps.Select(s => s.Topic), new[] { "Identity", "When", "Timezone", "Where" });
        Check("identity names the pixel check", steps[0].Why.Contains("pixel comparison"));
        Check("identity names the kept file", steps[0].Why.Contains("1.jpg"));
        Eq("a date off the file is read, not inferred", steps[1].Provenance, Decisions.Provenance.Read);
        Eq("an offset off the file is read", steps[2].Provenance, Decisions.Provenance.Read);
        Eq("no GPS anywhere is unknown, and says so", steps[3].Provenance, Decisions.Provenance.Unknown);
        Check("an unknown place explains itself", steps[3].Why.Contains("No copy has GPS"));

        Eq("the default list hides what was simply read", Decisions.List(c, Decisions.Filter.Inferred).Total, 0);
        Eq("everything lists every asset", Decisions.List(c, Decisions.Filter.All).Total, 3);
        EqSeq("duplicates lists the merged one", Decisions.List(c, Decisions.Filter.Duplicates).Rows.Select(x => x.Id), new[] { cid });
        Eq("all three lack a place", Decisions.List(c, Decisions.Filter.NoPlace).Total, 3);

        // ---- boundary cases: a person's verdict
        // a tone-graded copy: every pixel lifted evenly — flat slope, not identical
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("""
                INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256,
                                 dhash64, width, height, thumb, captured_at, utc_offset, state)
                VALUES(5,1,'/x/5.jpg','5.jpg',4800,0,'image','sha5',?,100,100,?,
                       '2021:05:01 10:00:00','+08:00','extracted');
                """);
            st.Bind(1, (ulong?)0xABCD).Bind(2, same.Select(b => unchecked((byte)(b + 10))).ToArray()).Done();
        });
        TryCluster(c, 4);
        Eq("a tone grade is put to a person, not merged", Outcome(1, 5), "variant");
        Eq("so it stands alone", c.ScalarInt("SELECT size FROM cluster JOIN member ON member.cluster_id=cluster.id WHERE file_id=5;"), 1);

        Pipeline.Decide(c, 1, 5, same: true);
        TryCluster(c, 4);
        Eq("'same' joins it", Outcome(1, 5), "youSame");
        Eq("and the group says who decided",
           c.ScalarInt("SELECT COUNT(*) FROM cluster JOIN member ON member.cluster_id=cluster.id WHERE file_id=5 AND method='chosen';"), 1);

        Pipeline.Decide(c, 1, 2, same: false);
        TryCluster(c, 4);
        Eq("'different' overrides a pixel match", Outcome(1, 2), "youDifferent");

        // ids change on rescan; content does not
        c.TryTransaction(() =>
        {
            // as a real rescan does: groups are rebuilt, files come back under new ids
            c.Run("DELETE FROM member; DELETE FROM cluster; UPDATE file SET id = id + 100, path = path || '.moved';");
        });
        TryCluster(c, 4);
        Eq("a verdict survives a rescan that renumbers every file", Outcome(101, 105), "youSame");

        Pipeline.Decide(c, 101, 105, same: null);
        Pipeline.Decide(c, 101, 102, same: null);
        TryCluster(c, 4);
        Eq("withdrawing a verdict restores the machine's judgement", Outcome(101, 105), "variant");
        Eq("both ways", Outcome(101, 102), "merged");
        c.TryTransaction(() =>
        {
            c.Run("""
                DELETE FROM member; DELETE FROM cluster; DELETE FROM file WHERE id = 105;
                UPDATE file SET id = id - 100, path = replace(path, '.moved', '');
                """);
        });
        TryCluster(c, 4);
        TryResolve(c);

        var recs = Export.Records(c);
        Eq("one export record per asset", recs.Count, 3);
        var merged = recs.FirstOrDefault(x => x.Asset == cid);
        Eq("the kept copy is the canonical one", merged?.Kept, "/x/1.jpg");
        EqSeq("its duplicate is listed", merged?.Duplicates, new[] { "/x/2.jpg" });
        Eq("a zoned time exports its UTC instant", merged?.InstantUTC, "2021-05-01T02:00:00Z");
    }

    public static void TestPreviewOrder()
    {
        Clusterer.Pair Pr(int a, Clusterer.Pair.Outcome o, double m)
        {
            return new Clusterer.Pair { A = a, B = a + 100, Distance = 1, OutcomeValue = o, MaeHi = m, MaeLo = m };
        }
        var order = Preview.WeakestFirst(new List<Clusterer.Pair> {
            Pr(1, Clusterer.Pair.Outcome.Variant, 20), Pr(2, Clusterer.Pair.Outcome.Merged, 1), Pr(3, Clusterer.Pair.Outcome.Variant, 6),
            Pr(4, Clusterer.Pair.Outcome.Merged, 3.9) }).Select(p => p.A);
        EqSeq("merges first, nearest the threshold first; then questions, most alike first", order, new[] { 4, 2, 3, 1 });
    }

    public static void TestPreview()
    {
        Console.WriteLine("\npreviewing the place dials");
        // one day: two fixes in Paris at 10:00 and 10:30, one bare photo at 12:00
        // (90 minutes on) — and a far-apart fix that stops "same day, same place"
        var ins = new List<Resolver.Input>
        {
            Input(1, Claim("2022:06:01 10:00:00", off: "+02:00", lat: 48.85, lon: 2.35)),
            Input(2, Claim("2022:06:01 10:30:00", off: "+02:00", lat: 48.86, lon: 2.34)),
            Input(3, Claim("2022:06:01 12:00:00", off: "+02:00")),
            Input(4, Claim("2022:06:01 18:00:00", off: "+02:00", lat: 45.76, lon: 4.83)),   // Lyon
        };
        var now = Resolver.Resolve(ins).Out;
        Eq("at 60 minutes the bare photo has no place", now.FirstOrDefault(x => x.ClusterID == 3)?.Lat == null, true);
        var wide = new Resolver.Params(); wide.TravelMinutes = 120;
        var pr = Preview.Places(ins, picks: new Dictionary<int, string>(), current: now, candidate: wide);
        EqSeq("at 120 minutes it gains one", pr.Changes.Select(x => x.ClusterID), new[] { 3 });
        Eq("and says it was gained", pr.Changes.FirstOrDefault()?.KindValue, Preview.PlaceChange.Kind.Gained);
        Eq("from the nearest fix", pr.Changes.FirstOrDefault()?.After.StartsWith("nearest fix", StringComparison.Ordinal), true);
        Eq("the count moves by exactly one", pr.Located, now.Count(x => x.Lat != null) + 1);
        var same = Preview.Places(ins, picks: new Dictionary<int, string>(), current: now, candidate: new Resolver.Params());
        Check("previewing the current setting changes nothing", same.Changes.Count == 0);
    }

    // ---------------------------------------------------------------- ingest

    /// `c.transaction { INSERT INTO source(path, added_at) VALUES(?,0) }`.
    private static void AddSource(Catalog c, string path)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,0);");
            st.Bind(1, path).Done();
        });
    }

    public static void TestIngest()
    {
        Console.WriteLine("\nscan and extract: resumable");
        var dir = Path.Combine(Path.GetTempPath(), $"pm-ingest-{Guid.NewGuid()}");
        var photos = Paths.Join(dir, "photos");
        try { Directory.CreateDirectory(Paths.Join(photos, "sub")); } catch { }
        Catalog? c = null;
        try
        {
            for (var i = 0; i < 40; i++)
                WriteJPEG(i % 4 == 0 ? Paths.Join(photos, "sub", $"p{i}.jpg") : Paths.Join(photos, $"p{i}.jpg"), seed: i);
            WriteText(Paths.Join(photos, "notes.jpg"), "not a photo");  // lies about itself
            c = OpenCatalog(Paths.Join(dir, "c.sqlite"));
            if (c == null) { Check("opens", false); return; }
            AddSource(c, photos);
            IngestBody(c, dir, photos);
        }
        finally { c?.Dispose(); RemoveDir(dir); }
    }

    private static void IngestBody(Catalog c, string dir, string photos)
    {
        // native separator, for LIKE patterns over file.path
        var sep = Paths.Sep.ToString();

        var sr = Ingest.Scan(c);
        Eq("every real photo is found", sr.Added, 40);
        Eq("a file named .jpg that is not one is skipped", c.ScalarInt("SELECT COUNT(*) FROM file WHERE path LIKE '%notes.jpg';"), 0);
        sr = Ingest.Scan(c);
        Eq("a second scan adds nothing", sr.Added, 0);
        Eq("and changes nothing", sr.Changed, 0);

        // interrupted: stop once the first batch is in
        var stop = new Ingest.Stop();
        var first = Ingest.Extract(c, workers: 2, batch: 5, stop: stop, progress: (done, _) => { if (done >= 10) stop.Set(); });
        var afterStop = c.ScalarInt("SELECT COUNT(*) FROM file WHERE state='extracted';");
        Check("a stopped run says so", first.Stopped);
        Check("what was read before the stop is kept", afterStop >= 10 && afterStop < 40);
        var rest = Ingest.Extract(c, workers: 2, batch: 5);
        Eq("the next run reads only what is left", rest.Total, 40 - afterStop);
        Eq("and then everything is read", c.ScalarInt("SELECT COUNT(*) FROM file WHERE state='extracted';"), 40);
        Eq("nothing is read twice or lost", c.ScalarInt("SELECT COUNT(DISTINCT sha256) FROM file;"), 40);
        Eq("a run with nothing left does nothing", Ingest.Extract(c, workers: 2).Total, 0);

        // a file that cannot be read is failed, not retried forever
        var broken = Paths.Join(photos, "broken.jpg");
        byte[] bytes;
        try { bytes = File.ReadAllBytes(Paths.Join(photos, "p1.jpg")); } catch { bytes = new byte[0]; }
        bytes = bytes.Take(16).ToArray();                         // a real JPEG header, then nothing
        try { File.WriteAllBytes(broken, bytes); } catch { }
        Ingest.Scan(c);
        Ingest.Extract(c, workers: 1);
        // an undecodable image keeps its content hash, so identical damaged copies
        // still group — it just has no pixels to compare
        Eq("a damaged image is kept by hash, without pixels",
           c.ScalarInt("SELECT COUNT(*) FROM file WHERE path LIKE '%broken.jpg' AND state='extracted' AND sha256 IS NOT NULL AND width=0;"), 1);
        // a file that cannot be opened at all is failed, and not retried forever
        var locked = Paths.Join(photos, "locked.jpg");
        WriteJPEG(locked, seed: 77);
        Ingest.Scan(c);
        // Swift: chmod(locked, 0). Windows has no mode bits: holding the file open
        // with no sharing makes it just as unopenable.
        Ingest.ExtractReport br;
        if (OperatingSystem.IsWindows())
        {
            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                br = Ingest.Extract(c, workers: 1);
        }
        else
        {
            File.SetUnixFileMode(locked, UnixFileMode.None);
            br = Ingest.Extract(c, workers: 1);
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        Eq("a file that cannot be opened is marked failed", br.Failed, 1);
        Eq("and not attempted again", Ingest.Extract(c, workers: 1).Total, 0);
        RemoveFile(locked);
        RemoveFile(broken);
        Ingest.Scan(c);

        // a file that changes is read again; a file that goes away is forgotten
        Thread.Sleep(1100);
        WriteJPEG(Paths.Join(photos, "p2.jpg"), seed: 999);
        RemoveFile(Paths.Join(photos, "p3.jpg"));
        sr = Ingest.Scan(c);
        Eq("a changed file is noticed", sr.Changed, 1);
        Eq("a deleted file is forgotten", sr.Removed, 1);
        Eq("and the changed one is read again", Ingest.Extract(c, workers: 1).Done, 1);

        // an unplugged drive is not an empty folder
        var parked = Paths.Join(dir, "parked");
        try { Directory.Move(photos, parked); } catch { }
        var before = c.ScalarInt("SELECT COUNT(*) FROM file;");
        sr = Ingest.Scan(c);
        EqSeq("a missing source is reported", sr.Unavailable, new[] { photos });
        Eq("and none of its files are forgotten", c.ScalarInt("SELECT COUNT(*) FROM file;"), before);

        // an interrupted walk must not conclude anything is gone
        try { Directory.Move(parked, photos); } catch { }
        sr = Ingest.Scan(c, limit: 5);
        Eq("a partial walk removes nothing", sr.Removed, 0);
        Ingest.Scan(c);
        // exclusions: a folder by name, files by pattern — and already-read files are forgotten
        try { Directory.CreateDirectory(Paths.Join(photos, "Screenshots")); } catch { }
        WriteJPEG(Paths.Join(photos, "Screenshots", "s1.jpg"), seed: 501);
        WriteJPEG(Paths.Join(photos, "keep.JPG"), seed: 502);
        Ingest.Scan(c);
        var expected = c.ScalarInt($"SELECT COUNT(*) FROM file WHERE path NOT LIKE '%{sep}Screenshots{sep}%' AND rel_path NOT LIKE 'sub/%';");
        var inSub = c.ScalarInt("SELECT COUNT(*) FROM file WHERE rel_path LIKE 'sub/%';");
        c.TryTransaction(() => c.Run("UPDATE source SET exclude = 'screenshots\nsub/*\n# a comment';"));
        sr = Ingest.Scan(c);
        Eq("a pattern's files are counted as excluded", sr.Excluded, inSub);   // a named folder is skipped whole
        Eq("and what was read from them is forgotten", c.ScalarInt("SELECT COUNT(*) FROM file;"), expected);
        Check("there was something to exclude", inSub > 0 && expected > 1);
        Check("the rest stays", c.ScalarInt("SELECT COUNT(*) FROM file WHERE path LIKE '%keep.JPG';") == 1);
        c.TryTransaction(() => c.Run("UPDATE source SET exclude = '*.jpg';"));
        sr = Ingest.Scan(c);
        Check("a glob matches whatever the case", c.ScalarInt("SELECT COUNT(*) FROM file;") == 0);
        c.TryTransaction(() => c.Run("UPDATE source SET exclude = NULL;"));
        Ingest.Scan(c);
    }

    // ---------------------------------------------------------------- names, sidecars

    public static void TestNamesAndSidecars()
    {
        Console.WriteLine("\nfilenames and sidecars");
        var pxlUTC = Resolver.Epoch("2025:07:20 16:12:54", "+00:00").Value;
        Eq("a Pixel name is a UTC instant", Names.ClaimValue("PXL_20250720_161254963.jpg"),
           new Names.Claim.Utc(pxlUTC, "Pixel filename (UTC)"));
        Eq("an IMG_ name is a wall clock", Names.ClaimValue("IMG_20240101_120000.jpg"),
           new Names.Claim.Wall("2024:01:01 12:00:00", "filename"));
        Eq("so is a VID_ name with milliseconds", Names.ClaimValue("VID_20241212_105113123.mp4"),
           new Names.Claim.Wall("2024:12:12 10:51:13", "filename"));
        Eq("a macOS screenshot", Names.ClaimValue("Screenshot 2024-03-05 at 09.08.07.png"),
           new Names.Claim.Wall("2024:03:05 09:08:07", "filename"));
        Eq("an Android screenshot", Names.ClaimValue("Screenshot_2019-01-02-03-04-05.png"),
           new Names.Claim.Wall("2019:01:02 03:04:05", "filename"));
        Eq("WhatsApp gives a date only", Names.ClaimValue("IMG-20240101-WA0001.jpg"),
           new Names.Claim.Wall("2024:01:01 00:00:00", "WhatsApp filename (date only)"));
        Eq("an epoch-ms name is UTC", Names.ClaimValue("mmexport1500000000000.jpg"),
           new Names.Claim.Utc(1500000000.0, "epoch filename (UTC)"));
        // audit R4: a 12-hour clock, and an hour of one digit
        Eq("a screenshot taken in the evening", Names.ClaimValue("Screenshot 2024-03-05 at 11.05.10 PM.png"),
           new Names.Claim.Wall("2024:03:05 23:05:10", "filename"));
        Eq("with the narrow space macOS puts before PM", Names.ClaimValue("Screenshot 2024-03-05 at 9.08.07\u202FPM.png"),
           new Names.Claim.Wall("2024:03:05 21:08:07", "filename"));
        Eq("a morning hour of one digit", Names.ClaimValue("Screenshot 2024-03-05 at 9.08.07 AM.png"),
           new Names.Claim.Wall("2024:03:05 09:08:07", "filename"));
        Eq("midnight on a 12-hour clock", Names.ClaimValue("Screenshot 2024-03-05 at 12.01.02 AM.png"),
           new Names.Claim.Wall("2024:03:05 00:01:02", "filename"));
        Eq("noon on a 12-hour clock", Names.ClaimValue("Screenshot 2024-03-05 at 12.01.02 PM.png"),
           new Names.Claim.Wall("2024:03:05 12:01:02", "filename"));
        Eq("a 24-hour name is unchanged", Names.ClaimValue("Screenshot 2024-03-05 at 23.05.10.png"),
           new Names.Claim.Wall("2024:03:05 23:05:10", "filename"));
        // audit R5: ten digits are a date only where an app is known to put one
        Eq("an epoch-seconds camera name", Names.ClaimValue("wx_camera_1500000000.jpg"),
           new Names.Claim.Utc(1500000000.0, "epoch filename (UTC)"));
        Eq("a name that is nothing but the number", Names.ClaimValue("1500000000.jpg"),
           new Names.Claim.Utc(1500000000.0, "epoch filename (UTC)"));
        Eq("an order number is not a date", Names.ClaimValue("invoice_1234567890.jpg"), null);
        Eq("nor a number inside a title", Names.ClaimValue("ticket 1600000000 scan.jpg"), null);
        Eq("an ordinary number is not a date", Names.ClaimValue("IMG_2207.JPG"), null);
        Eq("an impossible date is not a date", Names.ClaimValue("IMG_20241399_250000.jpg"), null);
        Eq("a Takeout year folder", Names.Folder("Photos from 2019/IMG_1.jpg").Year, 2019);
        Eq("an album folder", Names.Folder("Takeout/Google Photos/Iceland 2019/IMG_1.jpg").Album, "Iceland 2019");
        foreach (var storage in new[] { "F/IMG.jpg", "originals/0/IMG.jpg", "DCIM/100APPLE/IMG.jpg", "2019-07/IMG.jpg",
                                        "Photos Library.photoslibrary/originals/A/x.heic", "C3A1-44F2/IMG.jpg" })
        {
            Eq($"storage is not a place: {storage}", Names.Folder(storage).Album, null);
        }
        Eq("a place name survives", Names.Folder("DCIM/Botanic Garden/IMG.jpg").Album, "Botanic Garden");
        Eq("so does a non-Latin one", Names.Folder("東京/IMG.jpg").Album, "東京");

        // the cascade, against both collision conventions and mismatched case
        var dir = TempDir("pm-sc");
        try
        {
            foreach (var n in new[] { "IMG_0088 (1).jpeg.supplemental-metadata.json", "IMG_0899.HEIC.supplemental-metadata(1).json",
                                      "IMG_0460.mov.supplemental-metadata.json", "PXL_1.jpg.supplemental-metadata.json",
                                      "PXL_2.MP.jpg.json", "SCAN.json" })
            {
                WriteText(Paths.Join(dir, n), "{}");
            }
            var ix = new Sidecar.Index();
            string? Rule(string media) => Sidecar.Find(Paths.Join(dir, media), ix)?.Rule;
            Eq("collision number on the media", Rule("IMG_0088 (1).jpeg"), "exact");
            Eq("collision number on the sidecar", Rule("IMG_0899(1).HEIC"), "collision");
            Eq("extension case need not agree", Rule("IMG_0460.MOV"), "exact");
            Eq("an edit inherits from its origin", Rule("PXL_1-edited.jpg"), "edit of origin");
            Eq("a motion photo still", Rule("PXL_2.MP.jpg"), "bare");
            Eq("an extensionless match by stem", Rule("SCAN.tif"), "stem");
            Eq("no sidecar is no sidecar", Rule("UNRELATED.jpg"), null);
        }
        finally { RemoveDir(dir); }

        var json = """{"title":"IMG_1.jpg","photoTakenTime":{"timestamp":"1563120000"},"geoData":{"latitude":0.0,"longitude":0.0},"geoDataExif":{"latitude":44.46,"longitude":-110.83}}""";
        var f = Sidecar.Parse(Encoding.UTF8.GetBytes(json));
        Eq("the taken time is an instant", f?.TakenUTC, 1563120000.0);
        Eq("the camera's own fix is used", f?.Lat, 44.46);
        var nul = Sidecar.Parse(Encoding.UTF8.GetBytes("""{"geoData":{"latitude":0.0,"longitude":0.0}}"""));
        Eq("(0, 0) means no location", nul?.Lat, (double?)null);

        // every real sidecar in the workspace export, if present
        // A real Takeout export, if you have one: PM_TAKEOUT=/path/to/Takeout
        var takeout = Environment.GetEnvironmentVariable("PM_TAKEOUT");
        if (!string.IsNullOrEmpty(takeout) && Directory.Exists(takeout))
        {
            int total = 0, parsed = 0, timed = 0;
            foreach (var p in Walk(takeout))
            {
                if (!p.EndsWith(".json", StringComparison.Ordinal)) continue;
                total += 1;
                byte[]? d = null;
                try { d = File.ReadAllBytes(p); } catch { }
                if (d != null && Sidecar.Parse(d) is { } sf) { parsed += 1; if (sf.TakenUTC != null) timed += 1; }
            }
            if (total > 0)
            {
                Console.WriteLine($"    real sidecars: {parsed}/{total} parsed, {timed} with a capture instant");
                Check("every real sidecar parses", parsed == total);
            }
        }
    }

    // ---------------------------------------------------------------- instants

    public static void TestInstants()
    {
        Console.WriteLine("\nabsolute instants, and zones derived from them");
        Resolver.Claim C(string? t = null, string? off = null, double? lat = null, double? lon = null,
                         double? u = null, string? src = null, string? name = null, string? rule = null,
                         double? slat = null, double? slon = null, double mtime = 0)
        {
            var x = new Resolver.Claim { CapturedAt = t, UtcOffset = off, Lat = lat, Lon = lon, Mtime = mtime };
            x.UtcInstant = u; x.UtcSource = src; x.NameLocal = name; x.NameRule = rule;
            x.SidecarLat = slat; x.SidecarLon = slon;
            return x;
        }
        var noonAtPlus8UTC = Resolver.Epoch("2019:07:14 04:00:00", "+00:00").Value;   // 12:00 at +08:00

        // a wall clock and an instant of the same moment are its timezone
        var (r, st) = Resolver.Resolve(new List<Resolver.Input> { Input(1, C("2019:07:14 12:00:00", u: noonAtPlus8UTC, src: "Takeout sidecar")) });
        Eq("a clock plus an instant gives the offset", r[0].UtcOffset, "+08:00");
        Eq("and says how", r[0].ZoneSource, "clock + Takeout sidecar instant");
        Eq("counted as derived", st.ZoneDerived, 1);
        Eq("the instant agrees", r[0].Instant, noonAtPlus8UTC);

        // an instant alone, placed by a sidecar near a photo that records its offset
        (r, _) = Resolver.Resolve(new List<Resolver.Input>
        {
            Input(1, C("2019:07:14 09:00:00", off: "+08:00", lat: 1.29, lon: 103.85)),
            Input(2, C(u: noonAtPlus8UTC, src: "Takeout sidecar", slat: 1.30, slon: 103.84)),
        });
        var two = r.First(x => x.ClusterID == 2);
        Eq("an instant takes the zone of where it was taken", two.UtcOffset, "+08:00");
        Eq("and becomes a local time", two.LocalTime, "2019:07:14 12:00:00");
        Eq("its place is the sidecar's, as read", two.PlaceSource, "sidecar GPS");
        Eq("its time says where it came from", two.TimeSource, "Takeout sidecar");

        // an instant alone, no place: the nearest photo in time lends its zone
        (r, _) = Resolver.Resolve(new List<Resolver.Input>
        {
            Input(1, C("2019:07:14 09:00:00", off: "+08:00")),
            Input(2, C(u: noonAtPlus8UTC, src: "video container")),
        });
        Eq("an instant three hours from a zoned photo borrows its zone",
           r.FirstOrDefault(x => x.ClusterID == 2)?.ZoneSource, "nearest photo in time");

        // an instant with nothing near it is never given a zone
        (r, _) = Resolver.Resolve(new List<Resolver.Input>
        {
            Input(1, C("2019:07:09 09:00:00", off: "+08:00")),                 // five days earlier
            Input(2, C(u: noonAtPlus8UTC, src: "Pixel filename (UTC)")),
        });
        var lone = r.First(x => x.ClusterID == 2);
        Eq("a lone instant gets no zone", lone.UtcOffset, null);
        Eq("is shown in UTC, and says so", lone.TimeSource, "Pixel filename (UTC), shown in UTC");
        Eq("but keeps its instant", lone.Instant, noonAtPlus8UTC);

        // filename clocks rank between EXIF and the file date
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, C(name: "2020:01:02 03:04:05", rule: "filename", mtime: 1_700_000_000)) });
        Eq("a filename's clock beats the file date", r[0].TimeSource, "filename");
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, C("2021:05:05 05:05:05", name: "2020:01:02 03:04:05", rule: "filename")) });
        Eq("EXIF beats a filename", r[0].LocalTime, "2021:05:05 05:05:05");
        (r, _) = Resolver.Resolve(new List<Resolver.Input> { Input(1, C(u: noonAtPlus8UTC, src: "Takeout sidecar",
                                                                        name: "2019:07:14 00:00:00", rule: "WhatsApp filename (date only)")) });
        Eq("a date-only name derives no zone from midnight", r[0].UtcOffset, null);

        // a folder names a place only when its own fixes agree
        Resolver.Input InAlbum(int id, string album, string t, double? lat = null, double? lon = null)
        {
            var x = C(t, off: "+08:00", lat: lat, lon: lon); x.Album = album;
            return Input(id, x);
        }
        (r, st) = Resolver.Resolve(new List<Resolver.Input>
        {
            InAlbum(1, "Botanic Garden", "2016:05:01 10:00:00", lat: 1.3138, lon: 103.8159),
            InAlbum(2, "Botanic Garden", "2016:05:02 10:00:00", lat: 1.3150, lon: 103.8150),
            InAlbum(3, "Botanic Garden", "2016:05:03 10:00:00", lat: 1.3130, lon: 103.8165),
            InAlbum(4, "Botanic Garden", "2016:05:09 10:00:00"),            // no fix, alone on its day
            InAlbum(5, "Italy", "2019:02:01 10:00:00", lat: 41.90, lon: 12.50),    // Rome
            InAlbum(6, "Italy", "2019:02:04 10:00:00", lat: 43.77, lon: 11.25),    // Florence
            InAlbum(7, "Italy", "2019:02:07 10:00:00", lat: 40.85, lon: 14.27),    // Naples
            InAlbum(8, "Italy", "2019:02:09 10:00:00"),
        });
        Eq("a folder whose fixes agree names a place", r.FirstOrDefault(x => x.ClusterID == 4)?.PlaceSource, "same folder, same place");
        Eq("a folder that is a trip does not", r.FirstOrDefault(x => x.ClusterID == 8)?.Lat, (double?)null);
        Eq("and the refusal is counted", st.DeclinedFolderSpansTooFar, 1);

        // your rules: last, most specific first, never over evidence
        var inF = C("2017:03:05 10:00:00", off: "+08:00"); inF.Album = "Cottage";
        var bare = C("2017:06:01 10:00:00", off: "+08:00");
        var placedByFix = C("2017:06:02 10:00:00", off: "+08:00", lat: 1, lon: 1);
        var rules = new List<Resolver.PlaceRule>
        {
            new Resolver.PlaceRule { Id = 1, Folder = null, DayFrom = Resolver.DayNumber("2017:01:01 00:00:00"),
                                     DayTo = Resolver.DayNumber("2017:12:31 00:00:00"), Lat = 1.29, Lon = 103.85, Label = "2017, Singapore" },
            new Resolver.PlaceRule { Id = 2, Folder = "Cottage", DayFrom = null, DayTo = null, Lat = 3.14, Lon = 101.69, Label = "the cottage" },
        };
        (r, st) = Resolver.Resolve(new List<Resolver.Input> { Input(1, inF), Input(2, bare), Input(3, placedByFix) }, rules: rules);
        Eq("a folder rule beats a date rule", r.FirstOrDefault(x => x.ClusterID == 1)?.Lat, 3.14);
        Eq("a date rule places the rest of the year", r.FirstOrDefault(x => x.ClusterID == 2)?.PlaceSource, "your rule: 2017, Singapore");
        Eq("a rule never overrides evidence", r.FirstOrDefault(x => x.ClusterID == 3)?.PlaceSource, "measured");
        Eq("rules are counted", st.PlaceFromRule, 2);

        Eq("an offset that is not a real zone is refused",
           Resolver.DerivedOffset(local: "2019:07:14 12:07:00", instant: noonAtPlus8UTC), (double?)null);
        var lwo = VideoExtractor.LocalWithOffset("2021-04-14T08:00:00+0800");
        EqSeq("video local-with-offset parses",
              lwo == null ? null : new[] { lwo.Value.Item1, lwo.Value.Item2 },
              new[] { "2021:04:14 08:00:00", "+08:00" });
    }

    // ---------------------------------------------------------------- Takeout

    public static void TestTakeoutEndToEnd()
    {
        Console.WriteLine("\na Takeout-shaped folder, end to end");
        var dir = Path.Combine(Path.GetTempPath(), $"pm-to-{Guid.NewGuid()}");
        var year = Paths.Join(dir, "Takeout", "Google Photos", "Photos from 2019");
        try { Directory.CreateDirectory(year); } catch { }
        Catalog? c = null;
        try
        {
            void WriteSidecar(string media, long ts, double? lat = null, double? lon = null, string? title = null)
            {
                var o = new Dictionary<string, object>
                {
                    ["photoTakenTime"] = new Dictionary<string, object> { ["timestamp"] = Fmt.F($"{ts}") },
                };
                if (lat != null && lon != null) o["geoDataExif"] = new Dictionary<string, object> { ["latitude"] = lat.Value, ["longitude"] = lon.Value };
                if (title != null) o["title"] = title;
                var d = JsonSerializer.SerializeToUtf8Bytes(o);
                try { File.WriteAllBytes(Paths.Join(year, media + ".supplemental-metadata.json"), d); } catch { }
            }
            var t = (long)Resolver.Epoch("2019:07:14 04:00:00", "+00:00").Value;    // 12:00 at +08:00
            // A: EXIF clock, sidecar instant + GPS  → zone derived exactly
            WriteJPEG(Paths.Join(year, "A.jpg"), seed: 1, exifDate: "2019:07:14 12:00:00");
            WriteSidecar("A.jpg", t, lat: 1.29, lon: 103.85);
            // B: no EXIF date; sidecar instant + GPS nearby → zone of the place
            WriteJPEG(Paths.Join(year, "B.jpg"), seed: 2);
            WriteSidecar("B.jpg", t + 600, lat: 1.30, lon: 103.84);
            // C: a Pixel name and nothing else → a UTC instant, zone from the nearest photo in time
            WriteJPEG(Paths.Join(year, "PXL_20190714_050000000.jpg"), seed: 3);
            // D: renamed on export; the original name survives only in the sidecar title
            WriteJPEG(Paths.Join(year, "image(1).jpg"), seed: 4);
            WriteSidecar("image(1).jpg", 0, title: "IMG_20190714_130000.jpg");

            c = OpenCatalog(Paths.Join(dir, "c.sqlite"));
            if (c == null) { Check("opens", false); return; }
            AddSource(c, Paths.Join(dir, "Takeout"));
            Ingest.Scan(c);
            Eq("sidecars are not mistaken for photographs", c.ScalarInt("SELECT COUNT(*) FROM file;"), 4);
            Ingest.Extract(c, workers: 2);
            Eq("every sidecar is matched", c.ScalarInt("SELECT COUNT(*) FROM file WHERE sidecar IS NOT NULL;"), 3);
            Eq("the year folder is read", c.ScalarInt("SELECT COUNT(*) FROM file WHERE folder_year = 2019;"), 4);
            TryCluster(c, 4);
            if (TryResolve(c) is not { } res) { Check("resolves", false); return; }
            var cat = c;
            var sep = Paths.Sep.ToString();                 // file.path is native
            Resolver.Resolved? Row(string name)
            {
                var id = cat.ScalarInt($"SELECT m.cluster_id FROM member m JOIN file f ON f.id=m.file_id WHERE f.path LIKE '%{sep}{name}';");
                return res.Resolved.FirstOrDefault(x => x.ClusterID == id);
            }
            Eq("A: zone derived from its clock and its sidecar", Row("A.jpg")?.ZoneSource, "clock + Takeout sidecar instant");
            Eq("A: +08:00", Row("A.jpg")?.UtcOffset, "+08:00");
            Eq("B: dated by its sidecar", Row("B.jpg")?.TimeSource, "Takeout sidecar");
            Eq("B: local time at +08:00", Row("B.jpg")?.LocalTime, "2019:07:14 12:10:00");
            Eq("B: placed by its sidecar", Row("B.jpg")?.PlaceSource, "sidecar GPS");
            Eq("C: a Pixel name read as UTC, zoned by its neighbour",
               Row("PXL_20190714_050000000.jpg")?.LocalTime, "2019:07:14 13:00:00");
            Eq("D: dated by the name it had before export", Row("image(1).jpg")?.LocalTime, "2019:07:14 13:00:00");
            Eq("nothing fell back to the file date", res.Stats.TimeFromMtime, 0);
        }
        finally { c?.Dispose(); RemoveDir(dir); }
    }
}
