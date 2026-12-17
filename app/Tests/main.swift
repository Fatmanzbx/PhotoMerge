import Foundation

// Headless test harness. Exercises the engine's pure parts against real files and
// against hand-built cases from INHERITED.md. No UI, no actors.

var failures = 0
var checks = 0

func check(_ name: String, _ cond: Bool, _ detail: String = "") {
    checks += 1
    if cond { print("  ok    \(name)") }
    else { failures += 1; print("  FAIL  \(name)  \(detail)") }
}

func eq<T: Equatable>(_ name: String, _ got: T, _ want: T) {
    check(name, got == want, "got \(got), want \(want)")
}

// ---------------------------------------------------------------- BK-tree

func testBKTree() {
    print("\nBK-tree")
    let t = BKTree()
    t.add(0b0000, 1)
    t.add(0b0001, 2)          // distance 1 from the first
    t.add(0b1111, 3)          // distance 4
    t.add(0b0000, 4)          // duplicate key, must not collapse the node
    eq("stores duplicate keys", t.count, 4)
    eq("radius 0 finds both at distance 0", Set(t.query(0b0000, radius: 0)), Set([1, 4]))
    eq("radius 1 reaches distance 1", Set(t.query(0b0000, radius: 1)), Set([1, 2, 4]))
    eq("radius 4 reaches everything", Set(t.query(0b0000, radius: 4)), Set([1, 2, 3, 4]))
    eq("hamming is symmetric", BKTree.distance(0b1010, 0b0101), 4)
}

// ---------------------------------------------------------------- cascade

/// A synthetic 64x64 thumb filled with one value. MAE between two of them is
/// exactly the difference of those values, at every resolution — i.e. zero slope.
func flat(_ v: UInt8) -> [UInt8] { Array(repeating: v, count: 64 * 64) }

/// 64x64 with fine detail that survives at full size but averages away when shrunk
/// to 16x16 — the signature of two genuinely different photographs.
func detailed(_ seed: Int) -> [UInt8] {
    var out = [UInt8](repeating: 128, count: 64 * 64)
    var x = UInt64(seed &* 2654435761 &+ 1)
    for i in 0..<out.count {
        x ^= x << 13; x ^= x >> 7; x ^= x << 17          // xorshift, deterministic
        // high-frequency swing around a constant mean, so the 16x16 average matches
        out[i] = UInt8(truncatingIfNeeded: 128 &+ (Int(x % 121) - 60))
    }
    return out
}

func item(_ id: Int, sha: String? = nil, pixel: String? = nil, dhash: UInt64? = nil,
          bytes: Int = 1000, w: Int = 100, h: Int = 100, thumb: [UInt8]? = flat(128),
          capturedAt: String? = nil) -> Clusterer.Item {
    .init(id: id, sha: sha, pixel: pixel, dhash: dhash, bytes: bytes,
          width: w, height: h, thumb: thumb, capturedAt: capturedAt)
}

func testRealFindings() {
    print("\nfound on real photographs")
    let t = "2022:08:18 19:20:59"
    func it(_ id: Int, _ d: UInt64, at: String? = t, bytes: Int = 1000, mime: String = "image/jpeg", camera: Bool = true) -> Clusterer.Item {
        var x = item(id, dhash: d, bytes: bytes, capturedAt: at); x.mime = mime; x.hasCamera = camera; return x
    }
    // six bits apart: outside the dial of 4
    var r = Clusterer.cluster([it(1, 0), it(2, 0b111111)], radius: 4)
    eq("same second, just past the dial: put to the person", r.pairs.map(\.outcome), [.variant])
    eq("and never joined by the machine", r.groups.count, 2)
    r = Clusterer.cluster([it(1, 0, at: nil), it(2, 0b111111, at: nil)], radius: 4)
    eq("undated and past the dial: not compared, as before", r.pairs.count, 0)
    r = Clusterer.cluster([it(1, 0), it(2, 0b111111, at: "2022:08:18 19:21:00")], radius: 4)
    eq("a second apart and past the dial: not compared", r.pairs.count, 0)
    r = Clusterer.cluster([it(1, 0), it(2, 0x1ff)], radius: 4)
    eq("nine bits apart is too far even in the same second", r.pairs.count, 0)
    r = Clusterer.cluster([it(1, 0), it(2, 0b111111)], radius: 4, decisions: [Clusterer.PairKey(1, 2): true])
    eq("said to be the same, they join", r.groups.count, 1)
    r = Clusterer.cluster([it(1, 0), it(2, 0b111111)], radius: 0)
    eq("with matching by likeness off, nothing is asked", r.pairs.count, 0)

    // which copy is kept
    r = Clusterer.cluster([it(1, 0, bytes: 5000), it(2, 0, bytes: 3000, mime: "image/heic")], radius: 4)
    eq("the HEIC is kept over its larger JPEG conversion", r.groups[0].canonical, 1)
    r = Clusterer.cluster([it(1, 0, bytes: 5000, mime: "image/heic", camera: false), it(2, 0, bytes: 3000)], radius: 4)
    eq("the copy that names its camera is kept before format or size", r.groups[0].canonical, 1)
    r = Clusterer.cluster([it(1, 0, bytes: 5000), it(2, 0, bytes: 3000)], radius: 4)
    eq("otherwise the larger file, as before", r.groups[0].canonical, 0)
    var big = it(1, 0, bytes: 5000, camera: false); big = item(1, dhash: 0, bytes: 5000, w: 200, h: 200, capturedAt: t)
    r = Clusterer.cluster([big, it(2, 0, bytes: 3000, mime: "image/heic")], radius: 4)
    eq("more pixels still come first", r.groups[0].canonical, 0)
}

func testCascade() {
    print("\nidentity cascade")

    // Tier A
    var r = Clusterer.cluster([item(1, sha: "a"), item(2, sha: "a"), item(3, sha: "b")], radius: 0)
    eq("tier A groups byte-identical", r.groups.count, 2)
    eq("tier A counted", r.tierA, 1)

    // Tier B: same pixels, different bytes — the case that makes re-export cheap
    let t0 = "2021:01:01 10:00:00"
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p", capturedAt: t0), item(2, sha: "b", pixel: "p", capturedAt: t0)], radius: 0)
    eq("tier B groups identical pixels", r.groups.count, 1)
    // the same grid is not the same photograph when the moments, or the shapes, differ
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p", capturedAt: "2021:01:01 10:00:00"),
                           item(2, sha: "b", pixel: "p", capturedAt: "2021:01:02 10:00:00")], radius: 0)
    eq("tier B never joins two capture instants", r.groups.count, 2)
    eq("and counts the pair as a burst", r.separated, 1)
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p", w: 400, h: 300, capturedAt: t0),
                           item(2, sha: "b", pixel: "p", w: 300, h: 300, capturedAt: t0)], radius: 0)
    eq("tier B never joins a 4:3 frame to a square one", r.groups.count, 2)
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p", thumb: detailed(1), capturedAt: t0),
                           item(2, sha: "b", pixel: "p", thumb: detailed(1), capturedAt: t0)], radius: 0)
    eq("a rotated copy (same proportions, either way) still joins", r.groups.count, 1)
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p"), item(2, sha: "b", pixel: "p")], radius: 0)
    eq("two blank frames with no dates are not one photograph", r.groups.count, 2)
    eq("and are counted as unverifiable", r.unverifiable, 1)
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p", thumb: detailed(2)), item(2, sha: "b", pixel: "p", thumb: detailed(2))], radius: 0)
    eq("two undated frames with detail in them do join", r.groups.count, 1)
    eq("tier B labels the method", r.groups[0].method, "same image")

    // Tier C respects the radius dial, and only merges what verification confirms
    let near = [item(1, sha: "a", dhash: 0b0000, thumb: detailed(5)), item(2, sha: "b", dhash: 0b0011, thumb: detailed(5))]
    eq("radius 0 keeps distance-2 apart", Clusterer.cluster(near, radius: 0).groups.count, 2)
    eq("radius 2 joins them when pixels agree", Clusterer.cluster(near, radius: 2).groups.count, 1)

    // THE regression that matters: a dHash neighbour whose pixels disagree must not
    // be merged. Without this, radius 4 merged 117 unrelated photographs spanning
    // 2016-2026 on a real library.
    let collide = [item(1, sha: "a", dhash: 0b0000, thumb: detailed(1)),
                   item(2, sha: "b", dhash: 0b0011, thumb: detailed(2))]
    var v = Clusterer.cluster(collide, radius: 4)
    eq("different photographs are not merged", v.groups.count, 2)
    eq("rejected by the slope test", v.rejected > 0, true)

    // The three verdicts, which one resolution cannot distinguish. Measured on a
    // real library: all eleven candidates scored under 8 at 16x16, yet nine were
    // different photographs, one was an edit, and only one was a true duplicate.
    eq("flat and identical  -> confirm", Clusterer.verify(flat(100), flat(100)), Clusterer.Verdict.confirm)
    eq("flat and mid        -> review",  Clusterer.verify(flat(100), flat(112)), Clusterer.Verdict.review)
    eq("rising with detail  -> reject",  Clusterer.verify(detailed(3), detailed(4)), Clusterer.Verdict.reject)

    // A tone grade must never be merged away silently — it is a different picture
    // to look at, however identical its structure (INHERITED §2.22).
    let graded = [item(1, sha: "a", dhash: 0b0000, thumb: detailed(6)),
                  item(2, sha: "b", dhash: 0b0000, thumb: detailed(6).map { $0 &+ 12 })]
    v = Clusterer.cluster(graded, radius: 4)
    eq("a colour grade stays separate", v.groups.count, 2)
    eq("and is flagged for review", v.needsReview > 0, true)

    // shrink must average, not sample
    eq("shrink halves the grid", Clusterer.shrink(flat(200), from: 64, to: 16).count, 256)
    eq("shrink preserves a flat value", Clusterer.shrink(flat(200), from: 64, to: 16)[0], 200)

    // Transitive chaining must not sneak past the gate
    let chain = [item(1, sha: "a", dhash: 0b0000_0000, thumb: flat(10)),
                 item(2, sha: "b", dhash: 0b0000_1111, thumb: flat(120)),
                 item(3, sha: "c", dhash: 0b1111_1111, thumb: flat(240))]
    v = Clusterer.cluster(chain, radius: 4)
    eq("no transitive chain through unverified pairs", v.groups.count, 3)
    eq("longest chain stays 1", v.longestChain, 1)

    // A candidate with no thumb cannot be confirmed
    let blind = [item(1, sha: "a", dhash: 0b0000, thumb: nil),
                 item(2, sha: "b", dhash: 0b0001, thumb: nil)]
    eq("unverifiable candidates are not merged", Clusterer.cluster(blind, radius: 2).groups.count, 2)

    // Separation guard: a burst must survive as separate photographs even when
    // the frames look near-identical at 16x16. Nine frames of one scene, minutes
    // apart, were wrongly merged on a real library before this existed.
    let burst = (0..<5).map { n in
        item(n + 1, sha: "s\(n)", dhash: 0b0000, thumb: flat(100),
             capturedAt: "2025:07:04 22:23:4\(n)")
    }
    var bv = Clusterer.cluster(burst, radius: 4)
    eq("burst frames stay separate", bv.groups.count, 5)
    eq("separations are counted", bv.separated > 0, true)

    // ...but genuine copies, which share a capture instant, still merge
    let copies = [item(1, sha: "a", dhash: 0b0000, thumb: flat(100), capturedAt: "2025:07:04 22:23:40"),
                  item(2, sha: "b", dhash: 0b0001, thumb: flat(100), capturedAt: "2025:07:04 22:23:40")]
    bv = Clusterer.cluster(copies, radius: 4)
    eq("copies sharing an instant still merge", bv.groups.count, 1)

    // a missing capture time must not block a merge
    let oneUndated = [item(1, sha: "a", dhash: 0b0000, thumb: detailed(7), capturedAt: "2025:07:04 22:23:40"),
                      item(2, sha: "b", dhash: 0b0001, thumb: detailed(7), capturedAt: nil)]
    eq("missing date falls through to pixels", Clusterer.cluster(oneUndated, radius: 4).groups.count, 1)

    // The guards hold across tiers: two dated black frames must not be chained
    // together through an undated blank frame that tier C would join to each.
    let blanks = [item(1, sha: "a", pixel: "p", dhash: 0b0000, capturedAt: "2021:01:01 10:00:00"),
                  item(2, sha: "b", pixel: "q", dhash: 0b0001, capturedAt: nil),
                  item(3, sha: "c", pixel: "p", dhash: 0b0000, capturedAt: "2021:01:02 10:00:00")]
    let bl = Clusterer.cluster(blanks, radius: 4)
    eq("blank frames never chain two moments together", bl.groups.count, 3)
    check("and a blank pair is unverifiable, not an edit to review", bl.needsReview == 0 && bl.unverifiable > 0)

    // MAE itself
    eq("mae of identical thumbs", Clusterer.mae(flat(100), flat(100)), 0.0)
    eq("mae of 100 vs 108", Clusterer.mae(flat(100), flat(108)), 8.0)
    eq("mae rejects mismatched sizes", Clusterer.mae([1,2], [1,2,3]), 255.0)

    // Best copy: more pixels wins over larger file
    r = Clusterer.cluster([item(1, sha: "a", pixel: "p", bytes: 9_000, w: 100, h: 100, capturedAt: t0),
                           item(2, sha: "b", pixel: "p", bytes: 1_000, w: 400, h: 400, capturedAt: t0)], radius: 0)
    eq("keeps the larger resolution", r.groups[0].members[r.groups[0].canonical == 0 ? 0 : 0], 1)
    check("canonical is the 400x400 copy", r.groups[0].canonical == 1)
    eq("wasted counts only the losers", r.groups[0].wasted, 9_000)

    // Determinism: identical on every criterion must still order stably
    let tie = [item(7, sha: "x", pixel: "p", capturedAt: t0), item(3, sha: "y", pixel: "p", capturedAt: t0)]
    let a = Clusterer.cluster(tie, radius: 0).groups[0].members
    let b = Clusterer.cluster(tie.reversed(), radius: 0).groups[0].members
    eq("tie-break is deterministic", a.map { tie[$0].id }.first, b.map { tie.reversed()[$0].id }.first)

    // Empty input must not crash
    // groups that tie on bytes come out in the order of their first member, so the
    // cluster ids made from them are the same on every run (audit R2)
    let ties = (0..<40).map { Clusterer.Item(id: $0 + 1, sha: "t\($0)", pixel: nil, dhash: nil, bytes: 5, width: 4, height: 3) }
    eq("tied groups keep input order", Clusterer.cluster(ties, radius: 4).groups.map { $0.members[0] }, Array(0..<40))
    eq("empty input", Clusterer.cluster([], radius: 4).groups.count, 0)
}

// ---------------------------------------------------------------- video, tier D

func vid(_ id: Int, _ dur: Double, _ frames: [UInt64], bytes: Int = 1000,
         pixels: Int = 1920*1080, thumb: [UInt8]? = flat(120),
         at: String? = nil) -> Clusterer.Video {
    .init(id: id, duration: dur, frames: frames, bytes: bytes, pixels: pixels,
          thumb: thumb, capturedAt: at)
}

func testVideo() {
    print("\nvideo, tier D")

    let f: [UInt64] = [0x0f0f_0f0f, 0x3333_3333, 0xaaaa_aaaa]
    eq("same duration + frames is one recording",
       Clusterer.sameRecording(vid(1, 12.00, f), vid(2, 12.05, f)), true)
    eq("duration beyond tolerance is not",
       Clusterer.sameRecording(vid(1, 12.0, f), vid(2, 13.0, f)), false)
    eq("same duration, different frames is not",
       Clusterer.sameRecording(vid(1, 12.0, f), vid(2, 12.0, [1, 2, 3])), false)
    eq("no frames means no claim",
       Clusterer.sameRecording(vid(1, 12.0, []), vid(2, 12.0, [])), false)

    // a re-encode: duration rounds slightly differently, frames shift a bit
    let shifted = f.map { $0 ^ 0b11 }        // 2 bits per frame, inside the tolerance
    eq("a re-encode still matches", Clusterer.sameRecording(vid(1, 12.0, f), vid(2, 12.1, shifted)), true)

    // Two different files that look like one recording are put to the person, never
    // joined on three frames' word (audit D4, and the owner's rule: to review).
    var r = Clusterer.clusterVideos([vid(1, 12.0, f, bytes: 9000), vid(2, 12.05, f, bytes: 4000)])
    eq("look-alike clips are not joined by the machine", r.groups.count, 2)
    eq("the pair is put to the person", r.pairs.map(\.outcome), [.variant])
    eq("and counted", r.needsReview, 1)
    r = Clusterer.clusterVideos([vid(1, 12.0, f, bytes: 9000), vid(2, 12.05, f, bytes: 4000)],
                                decisions: [Clusterer.PairKey(1, 2): true])
    eq("said to be one recording, they group", r.groups.count, 1)
    eq("tier D counted", r.tierD, 1)
    eq("the larger file is kept", r.groups[0].canonical, 0)
    eq("wasted is the loser only", r.groups[0].wasted, 4000)
    r = Clusterer.clusterVideos([vid(1, 12.0, f), vid(2, 12.05, f)], decisions: [Clusterer.PairKey(1, 2): false])
    eq("said to be different, they stay apart", r.groups.count, 2)
    eq("and the verdict is remembered", r.pairs.map(\.outcome), [.youDifferent])
    var x = vid(1, 12.0, f, bytes: 9000), y = vid(2, 12.0, f, bytes: 9000)
    x.sha = "same"; y.sha = "same"
    r = Clusterer.clusterVideos([x, y])
    eq("byte-identical clips are one recording without asking", r.groups.count, 1)
    eq("with nothing to review", r.pairs.count, 0)

    // the separation guard applies to video too
    r = Clusterer.clusterVideos([vid(1, 12.0, f, at: "2022:01:01 10:00:00"),
                                 vid(2, 12.0, f, at: "2022:01:01 10:00:05")])
    eq("clips recorded at different instants stay apart", r.groups.count, 2)
    eq("separation counted", r.separated > 0, true)

    // two unrelated clips of the same length must not merge
    r = Clusterer.clusterVideos([vid(1, 30.0, f), vid(2, 30.0, [0xffff, 0x0000, 0xf0f0])])
    eq("same length, different content stays apart", r.groups.count, 2)

    eq("ISO-6709 parsed", VideoExtractor.parseISO6709("+37.7858-122.4064+010.000/")?.0 ?? 0, 37.7858)
    eq("null island rejected", VideoExtractor.parseISO6709("+00.0000+000.0000/") == nil, true)
    eq("frame pack round trip", VideoExtractor.unpack(VideoExtractor.pack(f)), f)
}

// ---------------------------------------------------------------- resolver

func claim(_ t: String?, off: String? = nil, lat: Double? = nil, lon: Double? = nil,
           mtime: Double = 0) -> Resolver.Claim {
    .init(capturedAt: t, utcOffset: off, lat: lat, lon: lon, mtime: mtime)
}
func input(_ id: Int, _ cs: Resolver.Claim...) -> Resolver.Input {
    .init(clusterID: id, claims: cs)
}

func testResolver() {
    print("\nresolver")

    // parsing and civil-date arithmetic
    eq("parses a capture time", Resolver.parse("2021:03:07 14:22:31")?.mo, 3)
    eq("rejects rubbish", Resolver.parse("not a date") == nil, true)
    eq("day number is monotonic",
       Resolver.dayNumber("2021:03:08 00:00:00")! - Resolver.dayNumber("2021:03:07 00:00:00")!, 1)
    eq("epoch 1970", Resolver.epoch("1970:01:01 00:00:00", "+00:00"), 0.0)
    eq("offset parsing +08:00", Resolver.offsetSeconds("+08:00"), 28800.0)
    eq("offset parsing -05:30", Resolver.offsetSeconds("-05:30"), -19800.0)
    eq("offset round trip", Resolver.offsetString(28800), "+08:00")
    eq("offset round trip negative", Resolver.offsetString(-19800), "-05:30")

    // INHERITED §2.6 — a capture time can only be wrong LATE, so earliest wins
    var (r, _) = Resolver.resolve([input(1,
        claim("2021:03:07 14:22:31"), claim("2023:09:01 10:00:00"))])
    eq("earliest plausible claim wins", r[0].localTime, "2021:03:07 14:22:31")

    // two copies with the same clock, only one saying its offset: the order they were
    // read in must not decide whether the offset is kept (audit R3)
    (r, _) = Resolver.resolve([input(1, claim("2021:03:07 14:22:31"), claim("2021:03:07 14:22:31", off: "+09:00"))])
    eq("an offset on the second copy is kept", r[0].utcOffset, "+09:00")
    (r, _) = Resolver.resolve([input(1, claim("2021:03:07 14:22:31", off: "+09:00"), claim("2021:03:07 14:22:31"))])
    eq("as it is on the first", r[0].utcOffset, "+09:00")

    // implausible dates are rejected, not merely ranked low
    (r, _) = Resolver.resolve([input(1, claim("1975:01:01 00:00:00"), claim("2021:03:07 14:22:31"))])
    eq("pre-1990 claim rejected", r[0].localTime, "2021:03:07 14:22:31")

    // mtime is a last resort and says so
    (r, _) = Resolver.resolve([input(1, claim(nil, mtime: 1_600_000_000))])
    eq("falls back to mtime", r[0].timeSource, "mtime (unreliable)")

    // INHERITED §2.5 — a timestamp shared by very many files is an export artifact
    let batch = (1...30).map { input($0, claim("2018:12:30 07:05:00")) }
    let (br, bs) = Resolver.resolve(batch)
    eq("batch timestamps downgraded", bs.batchDowngraded > 0, true)
    eq("and so nothing is dated by them", br.allSatisfy { $0.timeSource != "exif" }, true)

    // place: same day, same place
    let day = [input(1, claim("2022:08:16 09:00:00", off: "-06:00", lat: 44.47, lon: -110.72)),
               input(2, claim("2022:08:16 10:00:00", off: "-06:00", lat: 44.48, lon: -110.73)),
               input(3, claim("2022:08:16 11:00:00", off: "-06:00"))]
    var (dr, ds) = Resolver.resolve(day)
    eq("unlocated photo inherits the day's place", dr[2].placeSource, "same day, same place")
    eq("and the centre is near the fixes", abs(dr[2].lat! - 44.475) < 0.02, true)
    eq("measured fixes counted", ds.placeMeasured, 2)

    // ...but a day that spans too far must DECLINE, not average
    let travel = [input(1, claim("2022:08:16 09:00:00", off: "-06:00", lat: 44.47, lon: -110.72)),
                  input(2, claim("2022:08:16 21:00:00", off: "-06:00", lat: 40.76, lon: -111.89)),
                  input(3, claim("2022:08:16 15:00:00", off: "-06:00"))]
    (dr, ds) = Resolver.resolve(travel)
    eq("a travel day is declined, not averaged", dr[2].placeSource == "same day, same place", false)
    // a file dated only by its copy date shares no day with anything: no place, no zone from neighbours
    let copied = Resolver.resolve([input(1, claim("2019:07:14 10:00:00", off: "+08:00", lat: 48.8583, lon: 2.3511)),
                                   input(2, claim("2019:07:14 11:00:00", off: "+08:00", lat: 48.8590, lon: 2.3500)),
                                   input(3, claim(nil, mtime: Resolver.epoch("2019:07:14 12:00:00", "+00:00")!))]).out
    eq("a copy date is marked as such", copied[2].timeSource, "mtime (unreliable)")
    eq("it takes no place from the day it was copied", copied[2].placeSource, "none")
    eq("nor a zone from its neighbours", copied[2].zoneSource, "none")
    // centres on the sphere: a day either side of the antimeridian
    let c180 = Resolver.sphericalCentre([(0, 179.5), (0, -179.5)])
    check("a centre straddling 180° stays there, not at 0°", abs(abs(c180.1) - 180) < 0.01)
    eq("decline is counted", ds.declinedDaySpansTooFar > 0, true)

    // zone: only a MEASURED fix may certify one (INHERITED §2.16)
    let zoned = [input(1, claim("2017:07:11 12:00:00", off: "+08:00", lat: 1.29, lon: 103.85)),
                 input(2, claim("2017:07:11 13:00:00", lat: 1.30, lon: 103.86))]
    let (zr, zs) = Resolver.resolve(zoned)
    eq("zone learned from a nearby photo's own tag", zr[1].utcOffset, "+08:00")
    eq("and attributed honestly", zr[1].zoneSource, "from a nearby photo's own offset")
    eq("counted", zs.zoneFromPlace, 1)

    // a wall clock only becomes an instant once its zone is known
    (r, _) = Resolver.resolve([input(1, claim("2021:03:07 14:22:31"))])
    eq("no zone means no instant", r[0].instant == nil, true)
    (r, _) = Resolver.resolve([input(1, claim("2021:03:07 14:22:31", off: "+08:00"))])
    eq("with a zone, an instant exists", r[0].instant != nil, true)

    eq("day label round trip", Resolver.dayLabel(Resolver.dayNumber("2021:03:07 00:00:00")!), "7 Mar 2021")
    eq("day label handles January", Resolver.dayLabel(Resolver.dayNumber("2020:01:01 00:00:00")!), "1 Jan 2020")

    // haversine sanity
    check("haversine: Singapore to Kuala Lumpur ~316 km",
          abs(Resolver.haversineKM(1.29, 103.85, 3.139, 101.687) - 316) < 10)
}

// ---------------------------------------------------------------- ballot

func testBallot() {
    print("\nthe timezone ballot")

    eq("epoch-ms filename recognised",
       Ballot.epochMillisFromName("mmexport1500000000000.jpg"), 1500000000000.0)
    eq("a short number is not an epoch",
       Ballot.epochMillisFromName("IMG_2207.JPG") == nil, true)
    eq("candidates include the half-hour zones",
       Ballot.candidates.contains(5.5 * 3600), true)
    eq("candidates exclude invented ones",
       Ballot.candidates.contains(1.25 * 3600), false)

    // no signals at all ⇒ no ballot. Silence, not a guess.
    var ctx = Ballot.Context(day: 18000, photos: [])
    eq("nothing to go on means no candidates", Ballot.rank(ctx).ranked.isEmpty, true)

    // a neighbouring day is strong evidence when it is close
    ctx = Ballot.Context(day: 18000,
                         photos: (0..<5).map { .init(secondsOfDay: 36000 + $0 * 600, ev: nil, epochMillisName: nil) },
                         neighbourOffset: 8 * 3600, neighbourGapDays: 1)
    var r = Ballot.rank(ctx)
    eq("the neighbour's zone leads", r.ranked.first?.offsetString, "+08:00")

    // the daylight curve alone, with a longitude and no other evidence.
    // At 116.4°E solar noon is at UTC 12 − 116.4/15 = 04:13.
    // Photographed light peaking at 12:15 local therefore implies about +08:00.
    let peak = 12.25
    let evs: [Ballot.Photo] = (0..<9).map { i in
        let h = peak - 4 + Double(i)                       // 08:15 … 16:15
        let ev = 14 - abs(h - peak) * 1.5                  // brightest at the peak
        return .init(secondsOfDay: Int(h * 3600), ev: ev, epochMillisName: nil)
    }
    ctx = Ballot.Context(day: 18000, photos: evs, longitude: 116.4)
    r = Ballot.rank(ctx)
    // Daylight is a veto, not a pointer: back-testing 1,354 days showed that as a
    // ranking signal it was worse than nothing, because the centre of a day's
    // photography sits well after solar noon. It must still rule out the far side
    // of the world, and it must refuse to name an hour.
    check("daylight keeps the right offset in contention",
          r.ranked.contains { abs($0.offset - 8 * 3600) <= 3600 })
    check("daylight rules out the far side of the world",
          Ballot.rank(ctx).ranked.allSatisfy { abs($0.offset - 8 * 3600) < 10 * 3600 })
    check("daylight alone cannot name the hour", r.indistinguishable)
    check("and it says how it got there",
          r.signals.contains { $0.hasPrefix("Daylight") })

    // a filename with an absolute instant beats everything
    // 1500000000000 ms is 02:40:00 UTC, so a +08:00 clock reads 10:40:00.
    let ms = 1_500_000_000_000.0
    ctx = Ballot.Context(day: 17361,
                         photos: [.init(secondsOfDay: 10 * 3600 + 40 * 60,
                                        ev: nil, epochMillisName: ms)],
                         neighbourOffset: -5 * 3600, neighbourGapDays: 1)
    r = Ballot.rank(ctx)
    eq("an absolute filename pins the offset", r.ranked.first?.offsetString, "+08:00")
    // ...and when a neighbouring day flatly contradicts it, that is a conflict the
    // user should see, not something to resolve silently.
    check("a contradicted filename is flagged as indistinguishable", r.indistinguishable)

    // REFUSAL: two candidates that cannot be separated must not be offered
    ctx = Ballot.Context(day: 18000,
                         photos: (0..<5).map { .init(secondsOfDay: 36000 + $0 * 600, ev: nil, epochMillisName: nil) },
                         neighbourOffset: 8 * 3600, neighbourGapDays: 14)
    r = Ballot.rank(ctx)
    check("a fortnight-old neighbour is weak evidence", r.margin < 0.2)

    // the floor: a best score below it is not offered at all
    let saved = Ballot.confidenceFloor
    Ballot.confidenceFloor = 0.99
    eq("below the confidence floor, the ballot refuses", Ballot.rank(ctx).usable, false)
    Ballot.confidenceFloor = saved

    // ---- the ballot inside the resolver, end to end
    // Two days from one camera: the first tagged, the second bare. The second
    // should surface as a ballot, and picking should settle it.
    func day(_ n: Int, _ time: String, _ offset: String?, _ lat: Double? = nil,
             _ lon: Double? = nil) -> Resolver.Input {
        Resolver.Input(clusterID: n, claims: [Resolver.Claim(
            capturedAt: time, utcOffset: offset, lat: lat, lon: lon, mtime: 0,
            model: "X100V")])
    }
    // Eight days apart: past the resolver's two-day neighbour rule, but inside the
    // fortnight a ballot signal will look across. Only a ballot is left.
    var inputs = (0..<4).map { i in day(i, "2021:03:0\(i + 1) 12:00:00", "+08:00", 31.2, 121.5) }
    inputs += (0..<4).map { i in day(10 + i, "2021:03:1\(i + 2) 1\(i):00:00", nil) }
    var (res, st) = Resolver.resolve(inputs)
    let bs = Resolver.ballots(inputs, res)
    check("an unzoned day becomes a ballot", !bs.isEmpty)
    eq("only the unzoned days are balloted",
       bs.allSatisfy { b in res.contains { Resolver.dayNumber($0.localTime) == b.day && $0.utcOffset == nil } },
       true)
    check("the ballot explains itself", bs.first?.ballot.signals.isEmpty == false)
    check("the ballot is dated in words", bs.first?.dateLabel.contains("Mar") == true)
    check("the ballot names its evidence",
          bs.first?.ballot.signals.contains { $0.hasPrefix("Neighbouring day") } == true)
    // A neighbour and a camera habit agree on the hour but cannot rule out the hour
    // either side, so the ballot says so rather than picking (INHERITED §2.20).
    check("one hour either side cannot be separated", bs.first?.ballot.indistinguishable == true)
    // Every offered offset sits within an hour of the neighbour's. Note that
    // +08:45 (Eucla) outranks +09:00 — the real candidate list is not the integers.
    check("every offered offset is within an hour of the evidence",
          bs.first?.ballot.ranked.allSatisfy { abs($0.offset - 8 * 3600) <= 3600 } == true)
    eq("the best offered offset is the neighbour's",
       bs.first?.ballot.ranked.first?.offsetString, "+08:00")

    // picking one settles that day, and nothing else
    if let target = bs.first {
        (res, st) = Resolver.resolve(inputs, picks: [target.day: "+09:00"])
        let onThatDay = res.filter { Resolver.dayNumber($0.localTime) == target.day }
        check("the chosen day is zoned", onThatDay.allSatisfy { $0.utcOffset == "+09:00" })
        eq("and says who chose it", onThatDay.first?.zoneSource, "you chose it")
        check("the choice is counted", st.zoneFromYou == onThatDay.count)
        check("a chosen day becomes an instant", onThatDay.first?.instant != nil)
        // and it no longer appears on the ballot
        check("a settled day leaves the ballot",
              !Resolver.ballots(inputs, res).contains { $0.day == target.day })
    }

    // a day dated only from the filesystem is not balloted: the date is not a date
    let mtimeOnly = [Resolver.Input(clusterID: 99, claims: [Resolver.Claim(
        capturedAt: nil, utcOffset: nil, lat: nil, lon: nil, mtime: 1_600_000_000)])]
    let (mr, _) = Resolver.resolve(inputs + mtimeOnly)
    let mtimeDay = mr.first { $0.clusterID == 99 }.flatMap { Resolver.dayNumber($0.localTime) }
    check("a filesystem-dated day is not put to a vote",
          !Resolver.ballots(inputs + mtimeOnly, mr).contains { $0.day == mtimeDay })

    // a pick must never overrule what the file itself recorded
    let tagged = [day(0, "2021:03:01 12:00:00", "+08:00", 31.2, 121.5)]
    let d0 = Resolver.dayNumber("2021:03:01 12:00:00")!
    let (kept, _) = Resolver.resolve(tagged, picks: [d0: "-05:00"])
    eq("a pick does not overrule the file's own offset", kept.first?.utcOffset, "+08:00")
}

// ---------------------------------------------------------------- sniff

func testSniff(_ root: URL) {
    print("\nmagic-byte typing (INHERITED §2.2)")
    let fm = FileManager.default
    var seen: [String: Int] = [:]
    var mismatch: [(String, String, String)] = []
    var n = 0
    if let e = fm.enumerator(at: root, includingPropertiesForKeys: nil) {
        for case let u as URL in e {
            guard let r = Sniff.sniff(u) else { continue }
            seen[r.mime, default: 0] += 1
            // does the extension agree with the bytes?
            let ext = u.pathExtension.lowercased()
            let expected: String? = ["jpg": "image/jpeg", "jpeg": "image/jpeg",
                                     "png": "image/png", "heic": "image/heic",
                                     "mov": "video/mp4", "mp4": "video/mp4"][ext]
            if let expected, expected != r.mime { mismatch.append((u.lastPathComponent, ext, r.mime)) }
            n += 1
            if n >= 3000 { break }
        }
    }
    check("typed \(n) real files", n > 0)
    for (m, c) in seen.sorted(by: { $0.value > $1.value }) { print("        \(c)\t\(m)") }
    check("extension disagreements: \(mismatch.count)", true)
    for m in mismatch.prefix(5) { print("        \(m.0): .\(m.1) but bytes say \(m.2)") }
}

// ---------------------------------------------------------------- extract

func testExtract(_ root: URL) {
    print("\nextraction on real files")
    let fm = FileManager.default
    var urls: [URL] = []
    if let e = fm.enumerator(at: root, includingPropertiesForKeys: nil) {
        for case let u as URL in e {
            if let r = Sniff.sniff(u), r.kind == .image { urls.append(u) }
            if urls.count >= 200 { break }
        }
    }
    guard !urls.isEmpty else { check("found images", false); return }

    var withDate = 0, withGPS = 0, withHash = 0
    var hashes: [String: Int] = [:]
    for u in urls {
        guard let f = Extractor.extract(u, isImage: true) else { continue }
        if f.capturedAt != nil { withDate += 1 }
        if f.lat != nil { withGPS += 1 }
        if let p = f.pixelHash { withHash += 1; hashes[p, default: 0] += 1 }
    }
    check("extracted \(urls.count) images", withHash == urls.count,
          "only \(withHash) produced a pixel hash")
    print("        dated: \(withDate)/\(urls.count)   located: \(withGPS)/\(urls.count)")
    let collisions = hashes.values.filter { $0 > 1 }.count
    print("        pixel-hash groups with >1 member: \(collisions)")

    // determinism: the same file must hash the same twice
    if let u = urls.first,
       let a = Extractor.extract(u, isImage: true),
       let b = Extractor.extract(u, isImage: true) {
        eq("pixel hash is deterministic", a.pixelHash, b.pixelHash)
        eq("dhash is deterministic", a.dhash64, b.dhash64)
        eq("sha256 is deterministic", a.sha256, b.sha256)
    }
}

// ---------------------------------------------------------------- catalog

// ---------------------------------------------------------------- pipeline

/// The stages the *app* runs, against a real SQLite catalog. This exists because the
/// app once ran its own unverified copy of tier C while every other test here ran
/// `Clusterer` — so the cascade was green and the product merged unrelated photos.
func testPipeline() {
    print("\nthe pipeline the app runs")
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory())
        .appendingPathComponent("pm-pipe-\(UUID().uuidString)/catalog.sqlite")
    guard let c = try? Catalog(url: tmp) else { check("opens", false); return }
    defer { try? FileManager.default.removeItem(at: tmp.deletingLastPathComponent()) }

    // four images, one dHash, one instant: only the pixels can tell them apart
    //   1, 2  the same photograph, re-encoded (2 is smaller)
    //   3     a different photograph that happens to share a dHash
    //   4     a burst frame: same pixels as 1, but a second later
    let same = detailed(7)
    var reencoded = same; for i in stride(from: 0, to: reencoded.count, by: 97) { reencoded[i] &+= 1 }
    let rows: [(Int, [UInt8], String, Int)] = [
        (1, same,        "2021:05:01 10:00:00", 5000),
        (2, reencoded,   "2021:05:01 10:00:00", 3000),
        (3, detailed(8), "2021:05:01 10:00:00", 4000),
        (4, same,        "2021:05:01 10:00:01", 4500),
    ]
    try? c.transaction {
        let s0 = try c.prepare("INSERT INTO source(id, path, added_at) VALUES(1,'/x',0);")
        s0.done(); s0.finalize()
        let st = try c.prepare("""
            INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256,
                             dhash64, width, height, thumb, captured_at, utc_offset, state)
            VALUES(?,1,?,?,?,0,'image',?,?,100,100,?,?,'+08:00','extracted');
            """)
        for (id, thumb, t, size) in rows {
            st.bind(1, id).bind(2, "/x/\(id).jpg").bind(3, "\(id).jpg").bind(4, size)
              .bind(5, "sha\(id)").bind(6, UInt64(0xABCD)).bind(7, Data(thumb)).bind(8, t)
            st.done(); st.reset()
        }
        st.finalize()
    }
    guard let rep = try? Pipeline.cluster(c, radius: 4) else { check("clusters", false); return }
    eq("re-encoded copies merge; the rest stand alone", rep.assets, 3)
    eq("exactly one duplicate", rep.duplicates, 1)
    eq("the duplicate is the smaller re-encode",
       c.scalarInt("SELECT file_id FROM member WHERE role='duplicate';"), 2)
    eq("a different photograph with the same dHash is not merged",
       c.scalarInt("SELECT COUNT(*) FROM member m1 JOIN member m2 ON m1.cluster_id=m2.cluster_id WHERE m1.file_id=1 AND m2.file_id=3;"), 0)
    eq("a burst frame a second later is not merged",
       c.scalarInt("SELECT COUNT(*) FROM member m1 JOIN member m2 ON m1.cluster_id=m2.cluster_id WHERE m1.file_id=1 AND m2.file_id=4;"), 0)

    // every candidate is recorded, once, with what became of it
    func outcome(_ a: Int, _ b: Int) -> String? {
        guard let st = try? c.prepare("SELECT outcome FROM pair WHERE a=? AND b=?;") else { return nil }
        defer { st.finalize() }
        st.bind(1, a).bind(2, b)
        return st.step() ? st.text(0) : nil
    }
    eq("the re-encode is recorded as merged", outcome(1, 2), "merged")
    // same second, same dHash, different detail: a burst frame or a format conversion —
    // the machine cannot tell, so it asks (real photographs, Dec 2026)
    eq("the same-second look-alike is put to the person", outcome(1, 3), "variant")
    eq("the burst frame is recorded as a burst", outcome(1, 4), "burst")
    eq("each pair once", c.scalarInt("SELECT COUNT(*) FROM pair;"), 6)

    // the radius preview, over the same items the real run groups
    let pv = Preview.radii(Pipeline.imageItems(c), [0, 4])
    eq("radius 0 merges nothing by perceptual distance", pv.rows[0].merged, 0)
    eq("radius 4 merges the re-encode", pv.rows[1].merged, 1)
    eq("and shows it first among the samples", pv.samples[4]?.first.map { [$0.a, $0.b] }, [1, 2])
    eq("the preview matches the real run", pv.rows[1].duplicates, rep.duplicates)
    eq("previewing wrote nothing", c.scalarInt("SELECT COUNT(*) FROM pair WHERE outcome='merged';"), 1)

    // re-running replaces rather than accumulates
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("re-running the stage is idempotent", c.scalarInt("SELECT COUNT(*) FROM cluster;"), 3)

    // choosing the other copy
    Pipeline.keep(c, 2, siblings: [1, 2])
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("the chosen copy is kept", c.scalarInt("SELECT file_id FROM member WHERE role='canonical' AND file_id IN (1,2);"), 2)
    eq("the larger one becomes the duplicate", c.scalarInt("SELECT file_id FROM member WHERE role='duplicate';"), 1)
    eq("what is recoverable follows the choice",
       c.scalarInt("SELECT wasted FROM cluster JOIN member ON member.cluster_id=cluster.id WHERE file_id=2;"), 5000)
    eq("and the reason says who chose",
       c.scalarInt("SELECT COUNT(*) FROM member WHERE file_id=2 AND reason='kept: you chose this copy';"), 1)
    Pipeline.keep(c, 1, siblings: [1, 2])
    eq("one keeper per group", c.scalarInt("SELECT COUNT(*) FROM keeper;"), 1)
    Pipeline.keep(c, nil, siblings: [1, 2])
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("clearing the choice restores the ranking",
       c.scalarInt("SELECT file_id FROM member WHERE role='canonical' AND file_id IN (1,2);"), 1)

    // stored dials round-trip, and the resolve that the app runs uses them
    eq("no stored dials means defaults", Pipeline.params(c), Resolver.Params())
    var tuned = Resolver.Params(); tuned.travelMinutes = 15; tuned.dayRadiusKM = 5
    Pipeline.setParams(c, tuned)
    eq("stored dials read back", Pipeline.params(c), tuned)
    Pipeline.setRadius(c, 6)
    eq("stored radius reads back", Pipeline.radius(c), 6)
    Pipeline.setParams(c, .init()); Pipeline.setRadius(c, 4)

    // resolve writes one row per asset and honours a choice
    guard let res = try? Pipeline.resolve(c) else { check("resolves", false); return }
    eq("one resolution per asset", res.resolved.count, 3)
    eq("offsets read off the files", c.scalarInt("SELECT COUNT(*) FROM resolution WHERE zone_source='tag';"), 3)

    // ---- decisions, read back from the same catalog
    let cid = c.scalarInt("SELECT cluster_id FROM member WHERE file_id = 1;")
    guard let asset = Decisions.load(c, cluster: cid) else { check("decision loads", false); return }
    eq("the asset carries both copies", asset.files.count, 2)
    eq("the kept copy comes first", asset.canonical?.id, 1)
    let steps = Decisions.explain(asset)
    eq("four questions answered", steps.map(\.topic), ["Identity", "When", "Timezone", "Where"])
    check("identity names the pixel check", steps[0].why.contains("pixel comparison"))
    check("identity names the kept file", steps[0].why.contains("1.jpg"))
    eq("a date off the file is read, not inferred", steps[1].provenance, .read)
    eq("an offset off the file is read", steps[2].provenance, .read)
    eq("no GPS anywhere is unknown, and says so", steps[3].provenance, .unknown)
    check("an unknown place explains itself", steps[3].why.contains("No copy has GPS"))

    eq("the default list hides what was simply read", Decisions.list(c, .inferred).total, 0)
    eq("everything lists every asset", Decisions.list(c, .all).total, 3)
    eq("duplicates lists the merged one", Decisions.list(c, .duplicates).rows.map(\.id), [cid])
    eq("all three lack a place", Decisions.list(c, .noPlace).total, 3)

    // ---- boundary cases: a person's verdict
    // a tone-graded copy: every pixel lifted evenly — flat slope, not identical
    try? c.transaction {
        let st = try c.prepare("""
            INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256,
                             dhash64, width, height, thumb, captured_at, utc_offset, state)
            VALUES(5,1,'/x/5.jpg','5.jpg',4800,0,'image','sha5',?,100,100,?,
                   '2021:05:01 10:00:00','+08:00','extracted');
            """)
        st.bind(1, UInt64(0xABCD)).bind(2, Data(same.map { $0 &+ 10 })).done(); st.finalize()
    }
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("a tone grade is put to a person, not merged", outcome(1, 5), "variant")
    eq("so it stands alone", c.scalarInt("SELECT size FROM cluster JOIN member ON member.cluster_id=cluster.id WHERE file_id=5;"), 1)

    Pipeline.decide(c, 1, 5, same: true)
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("'same' joins it", outcome(1, 5), "youSame")
    eq("and the group says who decided",
       c.scalarInt("SELECT COUNT(*) FROM cluster JOIN member ON member.cluster_id=cluster.id WHERE file_id=5 AND method='chosen';"), 1)

    Pipeline.decide(c, 1, 2, same: false)
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("'different' overrides a pixel match", outcome(1, 2), "youDifferent")

    // ids change on rescan; content does not
    try? c.transaction {
        // as a real rescan does: groups are rebuilt, files come back under new ids
        try c.run("DELETE FROM member; DELETE FROM cluster; UPDATE file SET id = id + 100, path = path || '.moved';")
    }
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("a verdict survives a rescan that renumbers every file", outcome(101, 105), "youSame")

    Pipeline.decide(c, 101, 105, same: nil)
    Pipeline.decide(c, 101, 102, same: nil)
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("withdrawing a verdict restores the machine's judgement", outcome(101, 105), "variant")
    eq("both ways", outcome(101, 102), "merged")
    try? c.transaction {
        try c.run("""
            DELETE FROM member; DELETE FROM cluster; DELETE FROM file WHERE id = 105;
            UPDATE file SET id = id - 100, path = replace(path, '.moved', '');
            """)
    }
    _ = try? Pipeline.cluster(c, radius: 4)
    _ = try? Pipeline.resolve(c)

    let recs = Export.records(c)
    eq("one export record per asset", recs.count, 3)
    let merged = recs.first { $0.asset == cid }
    eq("the kept copy is the canonical one", merged?.kept, "/x/1.jpg")
    eq("its duplicate is listed", merged?.duplicates, ["/x/2.jpg"])
    eq("a zoned time exports its UTC instant", merged?.instantUTC, "2021-05-01T02:00:00Z")
}

func testPreviewOrder() {
    func pr(_ a: Int, _ o: Clusterer.Pair.Outcome, _ m: Double) -> Clusterer.Pair {
        .init(a: a, b: a + 100, distance: 1, outcome: o, maeHi: m, maeLo: m)
    }
    let order = Preview.weakestFirst([pr(1, .variant, 20), pr(2, .merged, 1), pr(3, .variant, 6),
                                      pr(4, .merged, 3.9)]).map(\.a)
    eq("merges first, nearest the threshold first; then questions, most alike first", order, [4, 2, 3, 1])
}

func testPreview() {
    print("\npreviewing the place dials")
    // one day: two fixes in Paris at 10:00 and 10:30, one bare photo at 12:00
    // (90 minutes on) — and a far-apart fix that stops "same day, same place"
    let ins = [
        input(1, claim("2022:06:01 10:00:00", off: "+02:00", lat: 48.85, lon: 2.35)),
        input(2, claim("2022:06:01 10:30:00", off: "+02:00", lat: 48.86, lon: 2.34)),
        input(3, claim("2022:06:01 12:00:00", off: "+02:00")),
        input(4, claim("2022:06:01 18:00:00", off: "+02:00", lat: 45.76, lon: 4.83)),   // Lyon
    ]
    let now = Resolver.resolve(ins).out
    eq("at 60 minutes the bare photo has no place", now.first { $0.clusterID == 3 }?.lat == nil, true)
    var wide = Resolver.Params(); wide.travelMinutes = 120
    let pr = Preview.places(ins, picks: [:], current: now, candidate: wide)
    eq("at 120 minutes it gains one", pr.changes.map(\.clusterID), [3])
    eq("and says it was gained", pr.changes.first?.kind, .gained)
    eq("from the nearest fix", pr.changes.first?.after.hasPrefix("nearest fix"), true)
    eq("the count moves by exactly one", pr.located, now.filter { $0.lat != nil }.count + 1)
    let same = Preview.places(ins, picks: [:], current: now, candidate: .init())
    check("previewing the current setting changes nothing", same.changes.isEmpty)
}

import ImageIO
import CoreGraphics
import UniformTypeIdentifiers

/// A small, distinct JPEG — real bytes for the real extractor.
func writeJPEG(_ url: URL, seed: Int, side: Int = 96, exifDate: String? = nil) {
    let cs = CGColorSpaceCreateDeviceRGB()
    guard let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8,
                              bytesPerRow: 0, space: cs,
                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return }
    var x = UInt64(seed &* 2654435761 &+ 7)
    func r() -> CGFloat { x ^= x << 13; x ^= x >> 7; x ^= x << 17; return CGFloat(x % 1000) / 1000 }
    for _ in 0..<12 {
        ctx.setFillColor(red: r(), green: r(), blue: r(), alpha: 1)
        ctx.fill(CGRect(x: r() * CGFloat(side), y: r() * CGFloat(side),
                        width: r() * CGFloat(side), height: r() * CGFloat(side)))
    }
    guard let img = ctx.makeImage(),
          let d = CGImageDestinationCreateWithURL(url as CFURL, UTType.jpeg.identifier as CFString, 1, nil)
    else { return }
    var props: [CFString: Any] = [:]
    if let exifDate {
        props[kCGImagePropertyExifDictionary] = [kCGImagePropertyExifDateTimeOriginal: exifDate]
    }
    CGImageDestinationAddImage(d, img, props as CFDictionary)
    CGImageDestinationFinalize(d)
}

func testIngest() {
    print("\nscan and extract: resumable")
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-ingest-\(UUID().uuidString)")
    let photos = dir.appendingPathComponent("photos")
    try? FileManager.default.createDirectory(at: photos.appendingPathComponent("sub"), withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    for i in 0..<40 {
        writeJPEG(photos.appendingPathComponent(i % 4 == 0 ? "sub/p\(i).jpg" : "p\(i).jpg"), seed: i)
    }
    try? Data("not a photo".utf8).write(to: photos.appendingPathComponent("notes.jpg"))  // lies about itself
    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction {
        let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
        st.bind(1, photos.path).done(); st.finalize()
    }

    var sr = Ingest.scan(c)
    eq("every real photo is found", sr.added, 40)
    eq("a file named .jpg that is not one is skipped", c.scalarInt("SELECT COUNT(*) FROM file WHERE path LIKE '%notes.jpg';"), 0)
    sr = Ingest.scan(c)
    eq("a second scan adds nothing", sr.added, 0)
    eq("and changes nothing", sr.changed, 0)

    // interrupted: stop once the first batch is in
    let stop = Ingest.Stop()
    let first = Ingest.extract(c, workers: 2, batch: 5, stop: stop) { done, _ in if done >= 10 { stop.set() } }
    let afterStop = c.scalarInt("SELECT COUNT(*) FROM file WHERE state='extracted';")
    check("a stopped run says so", first.stopped)
    check("what was read before the stop is kept", afterStop >= 10 && afterStop < 40)
    let rest = Ingest.extract(c, workers: 2, batch: 5)
    eq("the next run reads only what is left", rest.total, 40 - afterStop)
    eq("and then everything is read", c.scalarInt("SELECT COUNT(*) FROM file WHERE state='extracted';"), 40)
    eq("nothing is read twice or lost", c.scalarInt("SELECT COUNT(DISTINCT sha256) FROM file;"), 40)
    eq("a run with nothing left does nothing", Ingest.extract(c, workers: 2).total, 0)

    // a file that cannot be read is failed, not retried forever
    let broken = photos.appendingPathComponent("broken.jpg")
    var bytes = (try? Data(contentsOf: photos.appendingPathComponent("p1.jpg"))) ?? Data()
    bytes = bytes.prefix(16)                                  // a real JPEG header, then nothing
    try? bytes.write(to: broken)
    _ = Ingest.scan(c)
    _ = Ingest.extract(c, workers: 1)
    // an undecodable image keeps its content hash, so identical damaged copies
    // still group — it just has no pixels to compare
    eq("a damaged image is kept by hash, without pixels",
       c.scalarInt("SELECT COUNT(*) FROM file WHERE path LIKE '%broken.jpg' AND state='extracted' AND sha256 IS NOT NULL AND width=0;"), 1)
    // a file that cannot be opened at all is failed, and not retried forever
    let locked = photos.appendingPathComponent("locked.jpg")
    writeJPEG(locked, seed: 77)
    _ = Ingest.scan(c)
    chmod(locked.path, 0)
    let br = Ingest.extract(c, workers: 1)
    chmod(locked.path, 0o644)
    eq("a file that cannot be opened is marked failed", br.failed, 1)
    eq("and not attempted again", Ingest.extract(c, workers: 1).total, 0)
    try? FileManager.default.removeItem(at: locked)
    try? FileManager.default.removeItem(at: broken)
    _ = Ingest.scan(c)

    // a file that changes is read again; a file that goes away is forgotten
    Thread.sleep(forTimeInterval: 1.1)
    writeJPEG(photos.appendingPathComponent("p2.jpg"), seed: 999)
    try? FileManager.default.removeItem(at: photos.appendingPathComponent("p3.jpg"))
    sr = Ingest.scan(c)
    eq("a changed file is noticed", sr.changed, 1)
    eq("a deleted file is forgotten", sr.removed, 1)
    eq("and the changed one is read again", Ingest.extract(c, workers: 1).done, 1)

    // an unplugged drive is not an empty folder
    let parked = dir.appendingPathComponent("parked")
    try? FileManager.default.moveItem(at: photos, to: parked)
    let before = c.scalarInt("SELECT COUNT(*) FROM file;")
    sr = Ingest.scan(c)
    eq("a missing source is reported", sr.unavailable, [photos.path])
    eq("and none of its files are forgotten", c.scalarInt("SELECT COUNT(*) FROM file;"), before)

    // an interrupted walk must not conclude anything is gone
    try? FileManager.default.moveItem(at: parked, to: photos)
    sr = Ingest.scan(c, limit: 5)
    eq("a partial walk removes nothing", sr.removed, 0)
    _ = Ingest.scan(c)
    // exclusions: a folder by name, files by pattern — and already-read files are forgotten
    try? FileManager.default.createDirectory(at: photos.appendingPathComponent("Screenshots"), withIntermediateDirectories: true)
    writeJPEG(photos.appendingPathComponent("Screenshots/s1.jpg"), seed: 501)
    writeJPEG(photos.appendingPathComponent("keep.JPG"), seed: 502)
    _ = Ingest.scan(c)
    let expected = c.scalarInt("SELECT COUNT(*) FROM file WHERE path NOT LIKE '%/Screenshots/%' AND rel_path NOT LIKE 'sub/%';")
    let inSub = c.scalarInt("SELECT COUNT(*) FROM file WHERE rel_path LIKE 'sub/%';")
    try? c.transaction { try c.run("UPDATE source SET exclude = 'screenshots\nsub/*\n# a comment';") }
    sr = Ingest.scan(c)
    eq("a pattern's files are counted as excluded", sr.excluded, inSub)   // a named folder is skipped whole
    eq("and what was read from them is forgotten", c.scalarInt("SELECT COUNT(*) FROM file;"), expected)
    check("there was something to exclude", inSub > 0 && expected > 1)
    check("the rest stays", c.scalarInt("SELECT COUNT(*) FROM file WHERE path LIKE '%keep.JPG';") == 1)
    try? c.transaction { try c.run("UPDATE source SET exclude = '*.jpg';") }
    sr = Ingest.scan(c)
    check("a glob matches whatever the case", c.scalarInt("SELECT COUNT(*) FROM file;") == 0)
    try? c.transaction { try c.run("UPDATE source SET exclude = NULL;") }
    _ = Ingest.scan(c)

}

func testNamesAndSidecars() {
    print("\nfilenames and sidecars")
    let pxlUTC = Resolver.epoch("2025:07:20 16:12:54", "+00:00")!
    eq("a Pixel name is a UTC instant", Names.claim("PXL_20250720_161254963.jpg"),
       .utc(pxlUTC, rule: "Pixel filename (UTC)"))
    eq("an IMG_ name is a wall clock", Names.claim("IMG_20240101_120000.jpg"),
       .wall("2024:01:01 12:00:00", rule: "filename"))
    eq("so is a VID_ name with milliseconds", Names.claim("VID_20241212_105113123.mp4"),
       .wall("2024:12:12 10:51:13", rule: "filename"))
    eq("a macOS screenshot", Names.claim("Screenshot 2024-03-05 at 09.08.07.png"),
       .wall("2024:03:05 09:08:07", rule: "filename"))
    eq("an Android screenshot", Names.claim("Screenshot_2019-01-02-03-04-05.png"),
       .wall("2019:01:02 03:04:05", rule: "filename"))
    eq("WhatsApp gives a date only", Names.claim("IMG-20240101-WA0001.jpg"),
       .wall("2024:01:01 00:00:00", rule: "WhatsApp filename (date only)"))
    eq("an epoch-ms name is UTC", Names.claim("mmexport1500000000000.jpg"),
       .utc(1500000000.0, rule: "epoch filename (UTC)"))
    // audit R4: a 12-hour clock, and an hour of one digit
    eq("a screenshot taken in the evening", Names.claim("Screenshot 2024-03-05 at 11.05.10 PM.png"),
       .wall("2024:03:05 23:05:10", rule: "filename"))
    eq("with the narrow space macOS puts before PM", Names.claim("Screenshot 2024-03-05 at 9.08.07\u{202F}PM.png"),
       .wall("2024:03:05 21:08:07", rule: "filename"))
    eq("a morning hour of one digit", Names.claim("Screenshot 2024-03-05 at 9.08.07 AM.png"),
       .wall("2024:03:05 09:08:07", rule: "filename"))
    eq("midnight on a 12-hour clock", Names.claim("Screenshot 2024-03-05 at 12.01.02 AM.png"),
       .wall("2024:03:05 00:01:02", rule: "filename"))
    eq("noon on a 12-hour clock", Names.claim("Screenshot 2024-03-05 at 12.01.02 PM.png"),
       .wall("2024:03:05 12:01:02", rule: "filename"))
    eq("a 24-hour name is unchanged", Names.claim("Screenshot 2024-03-05 at 23.05.10.png"),
       .wall("2024:03:05 23:05:10", rule: "filename"))
    // audit R5: ten digits are a date only where an app is known to put one
    eq("an epoch-seconds camera name", Names.claim("wx_camera_1500000000.jpg"),
       .utc(1500000000.0, rule: "epoch filename (UTC)"))
    eq("a name that is nothing but the number", Names.claim("1500000000.jpg"),
       .utc(1500000000.0, rule: "epoch filename (UTC)"))
    eq("an order number is not a date", Names.claim("invoice_1234567890.jpg"), nil)
    eq("nor a number inside a title", Names.claim("ticket 1600000000 scan.jpg"), nil)
    eq("an ordinary number is not a date", Names.claim("IMG_2207.JPG"), nil)
    eq("an impossible date is not a date", Names.claim("IMG_20241399_250000.jpg"), nil)
    eq("a Takeout year folder", Names.folder("Photos from 2019/IMG_1.jpg").year, 2019)
    eq("an album folder", Names.folder("Takeout/Google Photos/Iceland 2019/IMG_1.jpg").album, "Iceland 2019")
    for storage in ["F/IMG.jpg", "originals/0/IMG.jpg", "DCIM/100APPLE/IMG.jpg", "2019-07/IMG.jpg",
                    "Photos Library.photoslibrary/originals/A/x.heic", "C3A1-44F2/IMG.jpg"] {
        eq("storage is not a place: \(storage)", Names.folder(storage).album, nil)
    }
    eq("a place name survives", Names.folder("DCIM/Botanic Garden/IMG.jpg").album, "Botanic Garden")
    eq("so does a non-Latin one", Names.folder("東京/IMG.jpg").album, "東京")

    // the cascade, against both collision conventions and mismatched case
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-sc-\(UUID().uuidString)")
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    for n in ["IMG_0088 (1).jpeg.supplemental-metadata.json", "IMG_0899.HEIC.supplemental-metadata(1).json",
              "IMG_0460.mov.supplemental-metadata.json", "PXL_1.jpg.supplemental-metadata.json",
              "PXL_2.MP.jpg.json", "SCAN.json"] {
        try? Data("{}".utf8).write(to: dir.appendingPathComponent(n))
    }
    let ix = Sidecar.Index()
    func rule(_ media: String) -> String? { Sidecar.find(dir.appendingPathComponent(media).path, ix)?.rule }
    eq("collision number on the media", rule("IMG_0088 (1).jpeg"), "exact")
    eq("collision number on the sidecar", rule("IMG_0899(1).HEIC"), "collision")
    eq("extension case need not agree", rule("IMG_0460.MOV"), "exact")
    eq("an edit inherits from its origin", rule("PXL_1-edited.jpg"), "edit of origin")
    eq("a motion photo still", rule("PXL_2.MP.jpg"), "bare")
    eq("an extensionless match by stem", rule("SCAN.tif"), "stem")
    eq("no sidecar is no sidecar", rule("UNRELATED.jpg"), nil)

    let json = #"{"title":"IMG_1.jpg","photoTakenTime":{"timestamp":"1563120000"},"geoData":{"latitude":0.0,"longitude":0.0},"geoDataExif":{"latitude":44.46,"longitude":-110.83}}"#
    let f = Sidecar.parse(Data(json.utf8))
    eq("the taken time is an instant", f?.takenUTC, 1563120000)
    eq("the camera's own fix is used", f?.lat, 44.46)
    let null = Sidecar.parse(Data(#"{"geoData":{"latitude":0.0,"longitude":0.0}}"#.utf8))
    eq("(0, 0) means no location", null?.lat, nil)

    // every real sidecar in the workspace export, if present
    // A real Takeout export, if you have one: PM_TAKEOUT=/path/to/Takeout ./test.sh
    let takeout = URL(fileURLWithPath: ProcessInfo.processInfo.environment["PM_TAKEOUT"] ?? "/nonexistent")
    if let e = FileManager.default.enumerator(atPath: takeout.path) {
        var total = 0, parsed = 0, timed = 0
        while let rel = e.nextObject() as? String {
            guard rel.hasSuffix(".json") else { continue }
            total += 1
            if let d = FileManager.default.contents(atPath: takeout.appendingPathComponent(rel).path),
               let sf = Sidecar.parse(d) { parsed += 1; if sf.takenUTC != nil { timed += 1 } }
        }
        if total > 0 {
            print("    real sidecars: \(parsed)/\(total) parsed, \(timed) with a capture instant")
            check("every real sidecar parses", parsed == total)
        }
    }
}

func testInstants() {
    print("\nabsolute instants, and zones derived from them")
    func c(_ t: String? = nil, off: String? = nil, lat: Double? = nil, lon: Double? = nil,
           u: Double? = nil, src: String? = nil, name: String? = nil, rule: String? = nil,
           slat: Double? = nil, slon: Double? = nil, mtime: Double = 0) -> Resolver.Claim {
        var x = Resolver.Claim(capturedAt: t, utcOffset: off, lat: lat, lon: lon, mtime: mtime)
        x.utcInstant = u; x.utcSource = src; x.nameLocal = name; x.nameRule = rule
        x.sidecarLat = slat; x.sidecarLon = slon
        return x
    }
    let noonAtPlus8UTC = Resolver.epoch("2019:07:14 04:00:00", "+00:00")!   // 12:00 at +08:00

    // a wall clock and an instant of the same moment are its timezone
    var (r, st) = Resolver.resolve([input(1, c("2019:07:14 12:00:00", u: noonAtPlus8UTC, src: "Takeout sidecar"))])
    eq("a clock plus an instant gives the offset", r[0].utcOffset, "+08:00")
    eq("and says how", r[0].zoneSource, "clock + Takeout sidecar instant")
    eq("counted as derived", st.zoneDerived, 1)
    eq("the instant agrees", r[0].instant, noonAtPlus8UTC)

    // an instant alone, placed by a sidecar near a photo that records its offset
    (r, _) = Resolver.resolve([
        input(1, c("2019:07:14 09:00:00", off: "+08:00", lat: 1.29, lon: 103.85)),
        input(2, c(u: noonAtPlus8UTC, src: "Takeout sidecar", slat: 1.30, slon: 103.84)),
    ])
    let two = r.first { $0.clusterID == 2 }!
    eq("an instant takes the zone of where it was taken", two.utcOffset, "+08:00")
    eq("and becomes a local time", two.localTime, "2019:07:14 12:00:00")
    eq("its place is the sidecar's, as read", two.placeSource, "sidecar GPS")
    eq("its time says where it came from", two.timeSource, "Takeout sidecar")

    // an instant alone, no place: the nearest photo in time lends its zone
    (r, _) = Resolver.resolve([
        input(1, c("2019:07:14 09:00:00", off: "+08:00")),
        input(2, c(u: noonAtPlus8UTC, src: "video container")),
    ])
    eq("an instant three hours from a zoned photo borrows its zone",
       r.first { $0.clusterID == 2 }?.zoneSource, "nearest photo in time")

    // an instant with nothing near it is never given a zone
    (r, _) = Resolver.resolve([
        input(1, c("2019:07:09 09:00:00", off: "+08:00")),                 // five days earlier
        input(2, c(u: noonAtPlus8UTC, src: "Pixel filename (UTC)")),
    ])
    let lone = r.first { $0.clusterID == 2 }!
    eq("a lone instant gets no zone", lone.utcOffset, nil)
    eq("is shown in UTC, and says so", lone.timeSource, "Pixel filename (UTC), shown in UTC")
    eq("but keeps its instant", lone.instant, noonAtPlus8UTC)

    // filename clocks rank between EXIF and the file date
    (r, _) = Resolver.resolve([input(1, c(name: "2020:01:02 03:04:05", rule: "filename", mtime: 1_700_000_000))])
    eq("a filename's clock beats the file date", r[0].timeSource, "filename")
    (r, _) = Resolver.resolve([input(1, c("2021:05:05 05:05:05", name: "2020:01:02 03:04:05", rule: "filename"))])
    eq("EXIF beats a filename", r[0].localTime, "2021:05:05 05:05:05")
    (r, _) = Resolver.resolve([input(1, c(u: noonAtPlus8UTC, src: "Takeout sidecar",
                                          name: "2019:07:14 00:00:00", rule: "WhatsApp filename (date only)"))])
    eq("a date-only name derives no zone from midnight", r[0].utcOffset, nil)

    // a folder names a place only when its own fixes agree
    func inAlbum(_ id: Int, _ album: String, _ t: String, lat: Double? = nil, lon: Double? = nil) -> Resolver.Input {
        var x = c(t, off: "+08:00", lat: lat, lon: lon); x.album = album
        return input(id, x)
    }
    (r, st) = Resolver.resolve([
        inAlbum(1, "Botanic Garden", "2016:05:01 10:00:00", lat: 1.3138, lon: 103.8159),
        inAlbum(2, "Botanic Garden", "2016:05:02 10:00:00", lat: 1.3150, lon: 103.8150),
        inAlbum(3, "Botanic Garden", "2016:05:03 10:00:00", lat: 1.3130, lon: 103.8165),
        inAlbum(4, "Botanic Garden", "2016:05:09 10:00:00"),            // no fix, alone on its day
        inAlbum(5, "Italy", "2019:02:01 10:00:00", lat: 41.90, lon: 12.50),    // Rome
        inAlbum(6, "Italy", "2019:02:04 10:00:00", lat: 43.77, lon: 11.25),    // Florence
        inAlbum(7, "Italy", "2019:02:07 10:00:00", lat: 40.85, lon: 14.27),    // Naples
        inAlbum(8, "Italy", "2019:02:09 10:00:00"),
    ])
    eq("a folder whose fixes agree names a place", r.first { $0.clusterID == 4 }?.placeSource, "same folder, same place")
    eq("a folder that is a trip does not", r.first { $0.clusterID == 8 }?.lat, nil)
    eq("and the refusal is counted", st.declinedFolderSpansTooFar, 1)

    // your rules: last, most specific first, never over evidence
    var inF = c("2017:03:05 10:00:00", off: "+08:00"); inF.album = "Cottage"
    let bare = c("2017:06:01 10:00:00", off: "+08:00")
    let placedByFix = c("2017:06:02 10:00:00", off: "+08:00", lat: 1, lon: 1)
    let rules = [Resolver.PlaceRule(id: 1, folder: nil, dayFrom: Resolver.dayNumber("2017:01:01 00:00:00"),
                                    dayTo: Resolver.dayNumber("2017:12:31 00:00:00"), lat: 1.29, lon: 103.85, label: "2017, Singapore"),
                 Resolver.PlaceRule(id: 2, folder: "Cottage", dayFrom: nil, dayTo: nil, lat: 3.14, lon: 101.69, label: "the cottage")]
    (r, st) = Resolver.resolve([input(1, inF), input(2, bare), input(3, placedByFix)], rules: rules)
    eq("a folder rule beats a date rule", r.first { $0.clusterID == 1 }?.lat, 3.14)
    eq("a date rule places the rest of the year", r.first { $0.clusterID == 2 }?.placeSource, "your rule: 2017, Singapore")
    eq("a rule never overrides evidence", r.first { $0.clusterID == 3 }?.placeSource, "measured")
    eq("rules are counted", st.placeFromRule, 2)

    eq("an offset that is not a real zone is refused",
       Resolver.derivedOffset(local: "2019:07:14 12:07:00", instant: noonAtPlus8UTC), nil)
    eq("video local-with-offset parses",
       VideoExtractor.localWithOffset("2021-04-14T08:00:00+0800").map { [$0.0, $0.1] },
       ["2021:04:14 08:00:00", "+08:00"])
}

func testTakeoutEndToEnd() {
    print("\na Takeout-shaped folder, end to end")
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-to-\(UUID().uuidString)")
    let year = dir.appendingPathComponent("Takeout/Google Photos/Photos from 2019")
    try? FileManager.default.createDirectory(at: year, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    func sidecar(_ media: String, _ ts: Int, lat: Double? = nil, lon: Double? = nil, title: String? = nil) {
        var o: [String: Any] = ["photoTakenTime": ["timestamp": String(ts)]]
        if let lat, let lon { o["geoDataExif"] = ["latitude": lat, "longitude": lon] }
        if let title { o["title"] = title }
        let d = try! JSONSerialization.data(withJSONObject: o)
        try? d.write(to: year.appendingPathComponent(media + ".supplemental-metadata.json"))
    }
    let t = Int(Resolver.epoch("2019:07:14 04:00:00", "+00:00")!)    // 12:00 at +08:00
    // A: EXIF clock, sidecar instant + GPS  → zone derived exactly
    writeJPEG(year.appendingPathComponent("A.jpg"), seed: 1, exifDate: "2019:07:14 12:00:00")
    sidecar("A.jpg", t, lat: 1.29, lon: 103.85)
    // B: no EXIF date; sidecar instant + GPS nearby → zone of the place
    writeJPEG(year.appendingPathComponent("B.jpg"), seed: 2)
    sidecar("B.jpg", t + 600, lat: 1.30, lon: 103.84)
    // C: a Pixel name and nothing else → a UTC instant, zone from the nearest photo in time
    writeJPEG(year.appendingPathComponent("PXL_20190714_050000000.jpg"), seed: 3)
    // D: renamed on export; the original name survives only in the sidecar title
    writeJPEG(year.appendingPathComponent("image(1).jpg"), seed: 4)
    sidecar("image(1).jpg", 0, title: "IMG_20190714_130000.jpg")

    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction {
        let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
        st.bind(1, dir.appendingPathComponent("Takeout").path).done(); st.finalize()
    }
    _ = Ingest.scan(c)
    eq("sidecars are not mistaken for photographs", c.scalarInt("SELECT COUNT(*) FROM file;"), 4)
    _ = Ingest.extract(c, workers: 2)
    eq("every sidecar is matched", c.scalarInt("SELECT COUNT(*) FROM file WHERE sidecar IS NOT NULL;"), 3)
    eq("the year folder is read", c.scalarInt("SELECT COUNT(*) FROM file WHERE folder_year = 2019;"), 4)
    _ = try? Pipeline.cluster(c, radius: 4)
    guard let res = try? Pipeline.resolve(c) else { check("resolves", false); return }
    func row(_ name: String) -> Resolver.Resolved? {
        let id = c.scalarInt("SELECT m.cluster_id FROM member m JOIN file f ON f.id=m.file_id WHERE f.path LIKE '%/\(name)';")
        return res.resolved.first { $0.clusterID == id }
    }
    eq("A: zone derived from its clock and its sidecar", row("A.jpg")?.zoneSource, "clock + Takeout sidecar instant")
    eq("A: +08:00", row("A.jpg")?.utcOffset, "+08:00")
    eq("B: dated by its sidecar", row("B.jpg")?.timeSource, "Takeout sidecar")
    eq("B: local time at +08:00", row("B.jpg")?.localTime, "2019:07:14 12:10:00")
    eq("B: placed by its sidecar", row("B.jpg")?.placeSource, "sidecar GPS")
    eq("C: a Pixel name read as UTC, zoned by its neighbour",
       row("PXL_20190714_050000000.jpg")?.localTime, "2019:07:14 13:00:00")
    eq("D: dated by the name it had before export", row("image(1).jpg")?.localTime, "2019:07:14 13:00:00")
    eq("nothing fell back to the file date", res.stats.timeFromMtime, 0)
}

func testCompanions() {
    print("\nLive Photos and motion photos")
    typealias S = Companions.Side
    func st(_ g: Int, _ ids: [String] = [], _ paths: [String]) -> S {
        S(group: g, contentIDs: Set(ids), stems: Set(paths.map(Companions.stem)))
    }
    func mv(_ g: Int, _ ids: [String] = [], _ paths: [String], _ d: Double) -> S {
        S(group: g, contentIDs: Set(ids), stems: Set(paths.map(Companions.stem)), duration: d)
    }
    eq("a Photos library's own naming shares a stem",
       Companions.stem("/L/0/ABC.heic"), Companions.stem("/L/0/ABC_3.mov"))
    eq("so does a Google motion pair", Companions.stem("/T/PXL_1.MP.jpg"), Companions.stem("/T/PXL_1.MP"))

    var p = Companions.pair(stills: [st(0, ["X"], ["/a/IMG_1.HEIC"])],
                            movies: [mv(0, ["X"], ["/b/totally_different.mov"], 2.5)])
    eq("the identifier decides, whatever the names", p[0]?.rule, "content identifier")

    // the §2.11 failure: a long unrelated video with the same name beside the real clip
    p = Companions.pair(stills: [st(0, [], ["/a/IMG_7.JPG"])],
                        movies: [mv(0, [], ["/a/IMG_7.MOV"], 36), mv(1, [], ["/a/IMG_7(1).MOV", "/a/IMG_7.mov"], 2.8)])
    eq("a name alone attaches only a short clip", p[0]?.movie, 1)
    p = Companions.pair(stills: [st(0, [], ["/a/IMG_8.JPG"])], movies: [mv(0, [], ["/a/IMG_8.MOV"], 36)])
    eq("a long video that shares a name is not a companion", p[0] == nil, true)

    p = Companions.pair(stills: [st(0, [], ["/a/IMG_9.JPG"])], movies: [mv(0, ["OTHER"], ["/a/IMG_9.MOV"], 2)])
    eq("a movie whose identifier names another still is not paired by name", p[0] == nil, true)

    p = Companions.pair(stills: [st(0, ["Y"], ["/a/P.HEIC"])],
                        movies: [mv(0, ["Y"], ["/a/P.MOV"], 2), mv(1, ["Y"], ["/b/P copy.MOV"], 2)])
    eq("a still keeps one companion", p.count, 1)

    // in the pipeline: one asset, and the clip is not a duplicate
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-live-\(UUID().uuidString)/c.sqlite")
    guard let c = try? Catalog(url: tmp) else { check("opens", false); return }
    defer { try? FileManager.default.removeItem(at: tmp.deletingLastPathComponent()) }
    try? c.transaction {
        try c.run("""
            INSERT INTO source(id, path, added_at) VALUES(1,'/L',0);
            INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256, width, height,
                             captured_at, utc_offset, content_id, state)
              VALUES(1,1,'/L/0/A.heic','0/A.heic',2000,0,'image','s1',100,100,'2021:05:01 10:00:00','+08:00','CID-1','extracted');
            INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256, width, height,
                             duration, frames, captured_at, content_id, state)
              VALUES(2,1,'/L/0/A_3.mov','0/A_3.mov',3000,0,'video','s2',100,100,2.5,X'00','2021:05:01 10:00:00','CID-1','extracted');
            """)
    }
    guard let rep = try? Pipeline.cluster(c, radius: 4) else { check("clusters", false); return }
    eq("a Live Photo is one photograph", rep.assets, 1)
    eq("and one Live Photo", rep.livePhotos, 1)
    eq("its clip is a companion", c.scalarInt("SELECT COUNT(*) FROM member WHERE role='companion';"), 1)
    eq("not a duplicate", c.scalarInt("SELECT COUNT(*) FROM member WHERE role='duplicate';"), 0)
    eq("so nothing is recoverable", c.scalarInt("SELECT SUM(wasted) FROM cluster;"), 0)
    eq("the still is kept", c.scalarInt("SELECT file_id FROM member WHERE role='canonical';"), 1)
    _ = try? Pipeline.resolve(c)
    let rec = Export.records(c).first
    eq("export names the clip as the companion", rec?.companion, "/L/0/A_3.mov")
    eq("and not as a duplicate", rec?.duplicates, [])
    eq("a Live Photo is not listed among duplicates", Decisions.list(c, .duplicates).total, 0)
    eq("but is among Live Photos", Decisions.list(c, .live).total, 1)
    if let a = Decisions.load(c, cluster: rec?.asset ?? 0) {
        eq("and says so", Decisions.identity(a).answer, "A Live Photo")
    }
}

func testExifTool() {
    print("\nexiftool, the lossless writer")
    guard let et = try? ExifTool() else { print("    (exiftool not installed — skipped)"); return }
    check("it starts, and reports a version", et.version != nil)
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-et-\(UUID().uuidString)")
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    let f = dir.appendingPathComponent("with space & 'quote'.jpg")
    writeJPEG(f, seed: 42, side: 256)
    let before = Extractor.extract(f, isImage: true)
    do {
        try et.write(f.path, [
            "EXIF:DateTimeOriginal": "2019:07:14 12:00:00", "EXIF:OffsetTimeOriginal": "+08:00",
            "XMP-xmp:CreateDate": "2019:07:14 12:00:00+08:00",
            "IPTC:DateCreated": "2019:07:14", "IPTC:TimeCreated": "12:00:00+08:00",
            "EXIF:GPSLatitude": "1.3", "EXIF:GPSLatitudeRef": "N",
            "EXIF:GPSLongitude": "103.8", "EXIF:GPSLongitudeRef": "E",
        ])
        check("writing reports success", true)
    } catch { check("writing reports success", false, "\(error)") }
    let back = (try? et.read(f.path, ["DateTimeOriginal", "OffsetTimeOriginal", "GPSLatitude", "XMP-xmp:CreateDate"])) ?? [:]
    eq("the capture date reads back", back["ExifIFD:DateTimeOriginal"], "2019:07:14 12:00:00")
    eq("so does its offset", back["ExifIFD:OffsetTimeOriginal"], "+08:00")
    eq("and the place", back["GPS:GPSLatitude"].flatMap(Double.init).map { ($0 * 10).rounded() / 10 }, 1.3)
    let after = Extractor.extract(f, isImage: true)
    eq("the pixels are untouched", after?.pixelHash, before?.pixelHash)
    check("while the bytes did change", after?.sha256 != before?.sha256)
    eq("our own reader now sees the date", after?.capturedAt, "2019:07:14 12:00:00")
    // a path that does not exist must fail loudly, not report success
    var failed = false
    do { try et.write(dir.appendingPathComponent("missing.jpg").path, ["EXIF:Artist": "x"]) } catch { failed = true }
    check("a failed write is an error", failed)
}

func testActRules() {
    print("\nwhat a merged copy is called and carries")
    eq("a RAW keeps its own extension", Act.outputExtension("/x/shot.NEF", mime: "image/tiff"), "nef")
    eq("as does a DNG", Act.outputExtension("/x/shot.dng", mime: "image/tiff"), "dng")
    eq("a TIFF with no extension gets one", Act.outputExtension("/x/scan", mime: "image/tiff"), "tif")
    eq("an HEIC named .jpg is written as .heic", Act.outputExtension("/x/IMG.jpg", mime: "image/heic"), "heic")
    eq("an AVIF keeps its name", Act.outputExtension("/x/a.avif", mime: "image/heic"), "avif")
    let gif = Act.tags(isVideo: false, local: "2020:05:01 12:00:00", offset: "+01:00", zoneSource: "tag", timeSource: "filename",
                       lat: 1.0, lon: 2.0, placeSource: "you entered it", fileHasGPS: false, options: .init(), mime: "image/gif")
    check("a GIF gets no EXIF, which it cannot hold", gif.keys.allSatisfy { !$0.hasPrefix("EXIF:") && !$0.hasPrefix("IPTC:") })
    eq("its date goes in XMP", gif["XMP-xmp:CreateDate"], "2020:05:01 12:00:00+01:00")
    check("and its place too", gif["XMP-exif:GPSLatitude"] != nil)
    let copied = Act.tags(isVideo: false, local: "2020:05:01 12:00:00", offset: nil, zoneSource: "none", timeSource: "mtime (unreliable)",
                          lat: 48.85, lon: 2.35, placeSource: "same day, same place", fileHasGPS: false, options: .init(writePlaces: true))
    check("a place worked out for a copy-dated file is never written", copied["EXIF:GPSLatitude"] == nil)
    check("nor is its date", copied["EXIF:DateTimeOriginal"] == nil)
}

/// A clean library must never lose a file because its original went away (audit D1, D2):
/// saving again after originals were deleted, or while a folder could not be read, used
/// to remove the clean copies — by then possibly the only ones.
func testSaveAgain() {
    print("\nsaving again after originals have gone")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let fm = FileManager.default
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-again-\(UUID().uuidString)")
    let src = dir.appendingPathComponent("src"), trip = src.appendingPathComponent("trip"), out = dir.appendingPathComponent("out")
    try? fm.createDirectory(at: trip, withIntermediateDirectories: true)
    defer { _ = chmod(trip.path, 0o755); try? fm.removeItem(at: dir) }
    for (i, day) in ["01", "02", "03"].enumerated() {
        writeJPEG(src.appendingPathComponent("p\(i).jpg"), seed: 40 + i, side: 200, exifDate: "2021:06:\(day) 10:00:00")
    }
    for (i, day) in ["01", "02"].enumerated() {
        writeJPEG(trip.appendingPathComponent("t\(i).jpg"), seed: 50 + i, side: 200, exifDate: "2021:07:\(day) 10:00:00")
    }
    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                         st.bind(1, src.path).done(); st.finalize() }
    func analyse() -> Ingest.ScanReport {
        let r = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        return r
    }
    func library() -> [String] {
        ((try? fm.subpathsOfDirectory(atPath: out.path)) ?? []).filter { $0.hasSuffix(".jpg") }.sorted()
    }
    _ = analyse()
    eq("five photographs are saved", (try? Act.run(c, root: out.path, workers: 2))?.written, 5)
    let full = library()

    // a folder that cannot be read is not a folder whose files are gone
    _ = chmod(trip.path, 0o000)
    let denied = analyse()
    eq("an unreadable folder's files are not forgotten", denied.removed, 0)
    _ = try? Act.run(c, root: out.path, workers: 2)
    eq("and saving again leaves the clean library whole", library(), full)
    _ = chmod(trip.path, 0o755)

    // the originals are deleted to free the card, one new photograph is added
    let p0 = fm.contents(atPath: src.appendingPathComponent("p0.jpg").path)
    try? fm.removeItem(at: src.appendingPathComponent("p0.jpg"))
    try? fm.removeItem(at: src.appendingPathComponent("p1.jpg"))
    writeJPEG(src.appendingPathComponent("p9.jpg"), seed: 49, side: 200, exifDate: "2021:08:01 10:00:00")
    let after = analyse()
    eq("the deleted originals leave the catalog", after.removed, 2)
    let second = try? Act.run(c, root: out.path, workers: 2)
    eq("the new photograph is written", second?.written, 1)
    eq("and the copies whose originals are gone are still there", library().count, 6)
    check("each of them", full.allSatisfy { library().contains($0) })
    eq("they are counted as only copies", second?.onlyCopies, 2)
    eq("a third save changes nothing", (try? Act.run(c, root: out.path, workers: 2))?.written, 0)
    eq("and still keeps them", library().count, 6)

    // an original that comes back is recognised: nothing is written twice
    try? p0?.write(to: src.appendingPathComponent("p0.jpg"))
    _ = analyse()
    let back = try? Act.run(c, root: out.path, workers: 2)
    eq("an original that returns is not written again", back?.written, 0)
    eq("and is no longer an only copy", back?.onlyCopies, 1)
    eq("the library is unchanged", library().count, 6)

    // undo removes what still has an original, never an only copy
    let u = Act.undo(c, root: out.path)
    eq("undo removes the copies that have originals", u.removed, 5)
    eq("and keeps the one that is the only copy", u.onlyCopies, 1)
    eq("which is still on disk", library().count, 1)
}

/// A scene with one thing in it that can be moved, saved at a chosen size and quality.
func writeScene(_ url: URL, seed: Int, side: Int, quality: Double, subjectAt: Double, exifDate: String? = nil) {
    let cs = CGColorSpaceCreateDeviceRGB()
    guard let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: 0, space: cs,
                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return }
    var x = UInt64(seed &* 2654435761 &+ 7)
    func r() -> CGFloat { x ^= x << 13; x ^= x >> 7; x ^= x << 17; return CGFloat(x % 1000) / 1000 }
    let s = CGFloat(side)
    for _ in 0..<14 {
        ctx.setFillColor(red: r(), green: r(), blue: r(), alpha: 1)
        ctx.fill(CGRect(x: r() * s, y: r() * s, width: r() * s * 0.6, height: r() * s * 0.6))
    }
    ctx.setFillColor(red: 0.95, green: 0.2, blue: 0.1, alpha: 1)
    ctx.fillEllipse(in: CGRect(x: CGFloat(subjectAt) * s, y: 0.45 * s, width: 0.12 * s, height: 0.12 * s))
    guard let img = ctx.makeImage(),
          let d = CGImageDestinationCreateWithURL(url as CFURL, UTType.jpeg.identifier as CFString, 1, nil) else { return }
    var props: [CFString: Any] = [kCGImageDestinationLossyCompressionQuality: quality]
    if let exifDate { props[kCGImagePropertyExifDictionary] = [kCGImagePropertyExifDateTimeOriginal: exifDate] }
    CGImageDestinationAddImage(d, img, props as CFDictionary)
    CGImageDestinationFinalize(d)
}

/// Alike on the whole but different in one place is asked about, not merged — and a
/// copy that was only re-encoded or resized still merges without asking (audit D3).
func testLocalDifference() {
    print("\nalike on the whole, different in one place")
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-local-\(UUID().uuidString)")
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    func thumb(_ name: String) -> [UInt8]? {
        Extractor.extract(dir.appendingPathComponent(name), isImage: true)?.thumb.map { [UInt8]($0) }
    }
    let when = "2022:05:05 10:00:00"
    for seed in 1...4 {
        writeScene(dir.appendingPathComponent("o\(seed).jpg"), seed: seed, side: 1600, quality: 0.92, subjectAt: 0.30, exifDate: when)
        writeScene(dir.appendingPathComponent("q\(seed).jpg"), seed: seed, side: 1600, quality: 0.30, subjectAt: 0.30, exifDate: when)
        writeScene(dir.appendingPathComponent("s\(seed).jpg"), seed: seed, side: 400, quality: 0.60, subjectAt: 0.30, exifDate: when)
        writeScene(dir.appendingPathComponent("m\(seed).jpg"), seed: seed, side: 1600, quality: 0.92, subjectAt: 0.36, exifDate: when)
        guard let o = thumb("o\(seed).jpg"), let q = thumb("q\(seed).jpg"), let s = thumb("s\(seed).jpg"),
              let m = thumb("m\(seed).jpg") else { check("thumbs \(seed)", false); continue }
        eq("scene \(seed): a heavily re-encoded copy still merges", Clusterer.verify(o, q), .confirm)
        eq("scene \(seed): a small resized copy still merges", Clusterer.verify(o, s), .confirm)
        check("scene \(seed): the whole-frame mean cannot see the subject move", Clusterer.measure(o, m).hi <= Clusterer.confirmMAE)
        eq("scene \(seed): the same second, the subject moved — asked, not merged", Clusterer.verify(o, m), .review)
    }
    // through the cascade: found, and put to the person rather than dropped
    func item(_ id: Int, _ name: String) -> Clusterer.Item? {
        guard let f = Extractor.extract(dir.appendingPathComponent(name), isImage: true) else { return nil }
        return Clusterer.Item(id: id, sha: f.sha256, pixel: f.pixelHash, dhash: f.dhash64, bytes: 1, width: f.width, height: f.height,
                              thumb: f.thumb.map { [UInt8]($0) }, capturedAt: f.capturedAt)
    }
    if let a = item(1, "o1.jpg"), let b = item(2, "q1.jpg"), let c = item(3, "m1.jpg") {
        let r = Clusterer.cluster([a, b, c], radius: 8)
        eq("the re-encode joins its original; the moved frame stays its own", r.groups.map(\.members.count).sorted(), [1, 2])
        check("and the moved frame is on the list to be decided",
              r.pairs.contains { $0.outcome == .variant && ($0.a == 3 || $0.b == 3) })
        let said = Clusterer.cluster([a, b, c], radius: 8, decisions: [Clusterer.PairKey(1, 3): true])
        eq("a person who says they are the same has them merged", said.groups.count, 1)
    } else { check("items", false) }
}

/// The list shown before a save (and saved after it) is what the save does: the same
/// files under the same names, and every extra copy named with the copy it shadows.
func testPlanList() {
    print("\nthe save, file by file")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-list-\(UUID().uuidString)")
    let src = dir.appendingPathComponent("src"), out = dir.appendingPathComponent("out")
    try? FileManager.default.createDirectory(at: src, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    writeJPEG(src.appendingPathComponent("A.jpg"), seed: 1, side: 200, exifDate: "2019:07:14 12:00:00")
    try? FileManager.default.copyItem(at: src.appendingPathComponent("A.jpg"), to: src.appendingPathComponent("A copy.jpg"))
    writeJPEG(src.appendingPathComponent("B.jpg"), seed: 2, side: 200, exifDate: "2019:07:15 09:30:00")
    writeJPEG(src.appendingPathComponent("C.jpg"), seed: 3, side: 200)            // no date: keeps its name
    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                         st.bind(1, src.path).done(); st.finalize() }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
    _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)

    let before = PlanList.preview(c)
    let photos = before.filter { $0.kind == .photo }, left = before.filter { $0.kind == .leftOut }
    eq("the preview lists every photo", photos.count, 3)
    eq("and the one extra copy", left.count, 1)
    check("naming the copy it is an extra of", left.first.map { ($0.kept as NSString).lastPathComponent.hasPrefix("A") } == true)
    check("an extra copy has no place in the library", left.allSatisfy { $0.target.isEmpty })
    eq("an undated photo keeps its name", photos.first { $0.source.hasSuffix("/C.jpg") }?.target, "Undated/C.jpg")
    let sm = Act.summary(c, options: .init())
    check("the rename example is a real photo and its new name",
          ["A.jpg", "A copy.jpg", "B.jpg"].contains(sm.exampleFrom) && sm.exampleTo.hasPrefix("2019/07/2019071"))
    eq("and it says so for a dated photo only", sm.exampleTo.hasPrefix("Undated/"), false)
    let csv = PlanList.csv(before)
    eq("the CSV has a header and a row per file", csv.components(separatedBy: "\r\n").filter { !$0.isEmpty }.count, 5)

    guard let r = try? Act.run(c, root: out.path, workers: 2) else { check("runs", false); return }
    eq("three written", r.written, 3)
    let after = PlanList.done(c, root: out.path)
    eq("afterwards the list holds what was written, under the names promised",
       Set(after.filter { $0.kind == .photo }.map(\.target)), Set(photos.map(\.target)))
    check("and every one of them is there",
          after.filter { $0.kind == .photo }.allSatisfy { FileManager.default.fileExists(atPath: out.appendingPathComponent($0.target).path) })
    eq("with the extra copy still listed as left out", after.filter { $0.kind == .leftOut }.count, 1)
    check("and no file was written beside the photos for the list", !FileManager.default.fileExists(atPath: out.appendingPathComponent("PhotoMerge — saved.csv").path))
}

func testAct() {
    print("\nwriting a merged copy")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-act-\(UUID().uuidString)")
    let src = dir.appendingPathComponent("src"), out = dir.appendingPathComponent("out")
    try? FileManager.default.createDirectory(at: src, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    let t = Int(Resolver.epoch("2019:07:14 04:00:00", "+00:00")!)       // 12:00 at +08:00
    func sidecar(_ media: String, _ ts: Int, lat: Double? = nil, lon: Double? = nil) {
        var o: [String: Any] = ["photoTakenTime": ["timestamp": String(ts)]]
        if let lat, let lon { o["geoDataExif"] = ["latitude": lat, "longitude": lon] }
        try? JSONSerialization.data(withJSONObject: o).write(to: src.appendingPathComponent(media + ".supplemental-metadata.json"))
    }
    writeJPEG(src.appendingPathComponent("A.jpg"), seed: 1, side: 200, exifDate: "2019:07:14 12:00:00")
    sidecar("A.jpg", t, lat: 1.29, lon: 103.85)
    try? FileManager.default.copyItem(at: src.appendingPathComponent("A.jpg"), to: src.appendingPathComponent("A copy.jpg"))
    writeJPEG(src.appendingPathComponent("B.jpg"), seed: 2, side: 200)            // no date inside
    sidecar("B.jpg", t + 60, lat: 1.30, lon: 103.84)
    writeJPEG(src.appendingPathComponent("C.jpg"), seed: 3, side: 200)            // nothing at all
    func shas(_ d: URL) -> [String: String] {
        var m: [String: String] = [:]
        for f in (try? FileManager.default.contentsOfDirectory(atPath: d.path)) ?? [] {
            if let data = FileManager.default.contents(atPath: d.appendingPathComponent(f).path) { m[f] = Extractor.sha(data) }
        }
        return m
    }
    let before = shas(src)

    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                         st.bind(1, src.path).done(); st.finalize() }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
    _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)

    // refusals first
    var refused = false
    do { _ = try Act.run(c, root: src.appendingPathComponent("inside").path, workers: 1) } catch { refused = true }
    check("a destination inside a source is refused", refused)

    guard let r = try? Act.run(c, root: out.path, workers: 2) else { check("runs", false); return }
    eq("one file per photograph — the duplicate is not written", r.written, 3)
    eq("nothing failed", r.failures.map(\.1), [])
    let a = out.appendingPathComponent("2019/07/20190714_120000.jpg")
    let b = out.appendingPathComponent("2019/07/20190714_120100.jpg")
    let undated = out.appendingPathComponent("Undated/C.jpg")
    for f in [a, b, undated] { check("written: \(f.path.dropFirst(out.path.count + 1))", FileManager.default.fileExists(atPath: f.path)) }
    let fb = Extractor.extract(b, isImage: true)
    eq("B now carries the date it only had in its sidecar", fb?.capturedAt, "2019:07:14 12:01:00")
    eq("and its offset", fb?.utcOffset, "+08:00")
    eq("and its place", fb?.lat.map { ($0 * 100).rounded() / 100 }, 1.3)
    let fa = Extractor.extract(a, isImage: true)
    eq("A gains the offset worked out from its clock and sidecar", fa?.utcOffset, "+08:00")
    let mt = (try? FileManager.default.attributesOfItem(atPath: a.path)[.modificationDate] as? Date)?.timeIntervalSince1970
    eq("the file date is the capture instant", mt.map { Int($0) }, t)
    eq("the originals are byte-for-byte untouched", shas(src), before)
    eq("every row verified", c.scalarInt("SELECT COUNT(*) FROM output WHERE state='verified' AND verified_at IS NOT NULL;"), 3)

    guard let again = try? Act.run(c, root: out.path, workers: 2) else { check("reruns", false); return }
    eq("running again writes nothing", again.written, 0)
    eq("and knows what is done", again.alreadyDone, 3)

    // the copy kept changes (as a keeper choice does): the old file goes, no `_2` appears
    let aCluster = c.scalarInt("SELECT m.cluster_id FROM member m JOIN file f ON f.id = m.file_id WHERE f.path LIKE '%/A.jpg';")
    try? c.transaction { try c.run("UPDATE member SET role = CASE role WHEN 'canonical' THEN 'duplicate' ELSE 'canonical' END WHERE cluster_id = \(aCluster);") }
    let swapped = try? Act.run(c, root: out.path, workers: 2)
    eq("the new keeper is written", swapped?.written, 1)
    let written = (try? FileManager.default.subpathsOfDirectory(atPath: out.path))?.filter { !$0.hasSuffix("/") && !$0.contains(".DS_Store") && $0.contains(".") } ?? []
    eq("and the library still holds one file per photograph", written.count, 3)
    check("with no _2 beside the old one", !written.contains { $0.contains("_2.") })
    eq("the manifest agrees", c.scalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 3)
    try? c.transaction { try c.run("UPDATE member SET role = CASE role WHEN 'canonical' THEN 'duplicate' ELSE 'canonical' END WHERE cluster_id = \(aCluster);") }
    _ = try? Act.run(c, root: out.path, workers: 2)

    // a crash mid-file leaves only a partial, which the next run replaces
    try? Data("half".utf8).write(to: URL(fileURLWithPath: Act.partialPath(undated.path)))
    try? c.transaction { try c.run("UPDATE output SET state='planned' WHERE target LIKE 'Undated/%';") }
    try? FileManager.default.removeItem(at: undated)
    _ = try? Act.run(c, root: out.path, workers: 1)
    check("a crash leftover is replaced", !FileManager.default.fileExists(atPath: Act.partialPath(undated.path))
                                        && FileManager.default.fileExists(atPath: undated.path))

    // a crash after a file was moved into place, before it was recorded: known by its hash
    try? c.transaction { try c.run("UPDATE output SET state='committing' WHERE target LIKE 'Undated/%';") }
    try? Data("stray".utf8).write(to: URL(fileURLWithPath: Act.partialPath(a.path)))
    let resumed = try? Act.run(c, root: out.path, workers: 1)
    eq("a file moved in just before a crash is not written twice", resumed?.written, 0)
    check("nor left beside itself as _2", !FileManager.default.fileExists(atPath: out.appendingPathComponent("Undated/C_2.jpg").path))
    eq("it is verified from what is on disk", c.scalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 3)
    check("and any half-written file is swept", !FileManager.default.fileExists(atPath: Act.partialPath(a.path)))

    // undo spares a file changed since it was written
    try? Data("edited by hand".utf8).write(to: b)
    let u = Act.undo(c, root: out.path)
    eq("undo removes what is still as written", u.removed, 2)
    eq("and leaves a file changed since", u.keptChanged, 1)
    check("so that file is still there", FileManager.default.fileExists(atPath: b.path))
    check("an emptied folder is tidied", !FileManager.default.fileExists(atPath: out.appendingPathComponent("Undated").path))
    eq("the originals are still untouched", shas(src), before)
}

func testAudit() {
    print("\nthe zone audit")
    func r(_ id: Int, _ t: String, _ off: String, _ la: Double, _ lo: Double, zone: String = "tag") -> Resolver.Resolved {
        var x = Resolver.Resolved(clusterID: id, localTime: t, timeSource: "exif", utcOffset: off, zoneSource: zone,
                                  lat: la, lon: lo, placeSource: "measured")
        x.instant = Resolver.epoch(t, off); return x
    }
    // consistent: nothing to report
    let ok = [r(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85), r(2, "2019:07:14 12:10:00", "+08:00", 1.29, 103.85)]
    eq("a consistent day raises nothing", Audit.zones(ok).count, 0)
    // 10 minutes and 1 km apart, 3 hours apart in zone; the inferred one is blamed
    let bad = [r(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85),
               r(2, "2019:07:14 09:10:00", "+05:00", 1.30, 103.86, zone: "nearest dated photo")]
    let f = Audit.zones(bad)
    eq("same place, same half hour, two zones", f.first?.kind, .samePlaceTwoZones)
    eq("the worked-out one is blamed", f.first?.clusterID, 2)
    // both read from their files: the neighbours decide, whichever was taken first
    let odd = [r(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85), r(2, "2019:07:14 12:10:00", "+08:00", 1.29, 103.85),
               r(3, "2019:07:14 12:20:00", "+08:00", 1.29, 103.85), r(4, "2019:07:13 20:25:00", "-08:00", 1.29, 103.85)]
    eq("the odd one out is blamed, not the first taken", Audit.zones(odd).map(\.clusterID), [4])
    eq("with the offset its neighbours share", Audit.zones(odd).first?.expected, "+08:00")
    // far from any town (mid-Pacific), an even split cannot be settled
    let even = [r(1, "2019:07:14 12:00:00", "-10:00", 5.0, -160.0), r(2, "2019:07:14 13:10:00", "-09:00", 5.0, -160.0)]
    eq("an even split puts both to the person", Set(Audit.zones(even).map(\.clusterID)), [1, 2])
    // a whole session on home time outnumbers the one right photo; the town's clock settles it
    var session = (0..<5).map { r($0, "2019:07:13 20:0\($0):00", "-08:00", 1.29, 103.85) }
    session.append(r(9, "2019:07:14 12:03:00", "+08:00", 1.29, 103.85))
    let sf = Audit.zones(session)
    check("the town's clock outweighs a wrong majority", !sf.contains { $0.clusterID == 9 })
    eq("every photo on home time is flagged", Set(sf.map(\.clusterID)), Set(0..<5))
    eq("the clock check alone flags a lone wrong zone", Audit.zones([r(1, "2019:01:10 04:00:00", "-08:00", 1.29, 103.85)]).first?.kind, .placeClock)
    eq("with the offset clocks there showed", Audit.zones([r(1, "2019:01:10 04:00:00", "-08:00", 1.29, 103.85)]).first?.expected, "+08:00")
    eq("daylight saving is the town's, not a guess", Audit.zones([r(1, "2019:07:10 12:00:00", "+01:00", 38.7251, -9.1498),
                                                                r(2, "2019:01:10 12:00:00", "+00:00", 38.7251, -9.1498)]).count, 0)
    eq("a zone the person set is left alone", Audit.zones([r(1, "2019:01:10 04:00:00", "-08:00", 1.29, 103.85, zone: "you corrected it")]).count, 0)
    // a flight: far apart, so different zones are fine
    let flight = [r(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85), r(2, "2019:07:14 06:20:00", "+02:00", 48.86, 2.35)]
    eq("far apart, different zones are no contradiction", Audit.zones(flight).count, 0)
    // the place disputes, where no town is near: three tagged neighbours agree, one inferred differs
    var many = (0..<3).map { r($0, "2019:07:1\($0) 12:00:00", "+08:00", 5.0, -160.0) }
    many.append(r(9, "2019:07:20 12:00:00", "+09:00", 5.01, -160.01, zone: "nearest dated photo"))
    eq("an offset the place disputes is flagged", Audit.zones(many).first { $0.clusterID == 9 }?.kind, .placeDisagrees)
    eq("with what the place records", Audit.zones(many).first?.expected, "+08:00")

    // correcting keeps the instant and moves the clock
    let wrong = input(1, claim("2018:03:10 01:15:30", off: "-08:00", lat: 1.2903, lon: 103.8520))
    let (fixed, st) = Resolver.resolve([wrong], fixes: [1: Resolver.Fix(offset: "+08:00")])
    eq("a correction moves the wall clock", fixed[0].localTime, "2018:03:10 17:15:30")
    eq("and keeps the instant", fixed[0].instant, Resolver.epoch("2018:03:10 01:15:30", "-08:00"))
    eq("and says who corrected it", fixed[0].zoneSource, "you corrected it")
    eq("counted", st.zoneCorrected, 1)
    let tags = Act.tags(isVideo: false, local: fixed[0].localTime, offset: fixed[0].utcOffset,
                        zoneSource: fixed[0].zoneSource, timeSource: fixed[0].timeSource, lat: nil, lon: nil,
                        placeSource: "measured", fileHasGPS: true, options: .init())
    eq("the merged copy writes the corrected clock", tags["EXIF:DateTimeOriginal"], "2018:03:10 17:15:30")
    // or the clock was right and only the zone was wrong: the clock stays, the moment moves
    let kept = Resolver.resolve([wrong], fixes: [1: Resolver.Fix(offset: "+08:00", keepClock: true)]).out[0]
    eq("keeping the clock leaves the wall time", kept.localTime, "2018:03:10 01:15:30")
    eq("and moves the instant to that clock in the new zone", kept.instant, Resolver.epoch("2018:03:10 01:15:30", "+08:00"))
    eq("under the corrected offset", kept.utcOffset, "+08:00")
    eq("and the corrected offset", tags["EXIF:OffsetTimeOriginal"], "+08:00")
}

func testManual() {
    print("\nfilled in by hand")
    func near(_ a: (lat: Double, lon: Double)?, _ la: Double, _ lo: Double) -> Bool {
        guard let a else { return false }; return abs(a.lat - la) < 1e-4 && abs(a.lon - lo) < 1e-4
    }
    check("decimal pair", near(Manual.coordinate("38.7251, -9.1498"), 38.7251, -9.1498))
    check("space separated", near(Manual.coordinate("38.7251 -9.1498"), 38.7251, -9.1498))
    check("hemispheres", near(Manual.coordinate("33.87S 151.21E"), -33.87, 151.21))
    check("west is negative", near(Manual.coordinate("40.7128 N, 74.0060 W"), 40.7128, -74.006))
    check("degrees, minutes, seconds", near(Manual.coordinate("38°43'30\"N 9°8'59\"W"), 38.725, -9.149722))
    check("longitude first, when the letters say so", near(Manual.coordinate("9.1498W, 38.7251N"), 38.7251, -9.1498))
    check("negative decimals", near(Manual.coordinate("-33.87, 151.21"), -33.87, 151.21))
    check("a west longitude written first keeps its sign", near(Manual.coordinate("74.0060W 40.7128N"), 40.7128, -74.006))
    eq("out of range is refused", Manual.coordinate("95, 10") == nil, true)
    eq("(0, 0) is refused", Manual.coordinate("0, 0") == nil, true)
    eq("rubbish is refused", Manual.coordinate("Lisbon") == nil, true)

    // selection, as in Finder
    let order = [10, 11, 12, 13, 14]
    var sel = Manual.click([], anchor: nil, order: order, id: 11, command: false, shift: false)
    eq("a click selects one", sel.selected, [11])
    sel = Manual.click(sel.selected, anchor: sel.anchor, order: order, id: 13, command: false, shift: true)
    eq("⇧-click selects the range", sel.selected, [11, 12, 13])
    sel = Manual.click(sel.selected, anchor: sel.anchor, order: order, id: 12, command: true, shift: false)
    eq("⌘-click toggles one off", sel.selected, [11, 13])
    sel = Manual.click(sel.selected, anchor: sel.anchor, order: order, id: 14, command: true, shift: true)
    eq("⌘⇧-click adds a range", sel.selected, [11, 12, 13, 14])
    sel = Manual.click(sel.selected, anchor: sel.anchor, order: order, id: 10, command: false, shift: false)
    eq("a plain click starts over", sel.selected, [10])

    // precedence: an entry fills gaps and guesses, never evidence
    let noDate = input(1, claim(nil, mtime: 1_700_000_000))
    let exif = input(2, claim("2019:05:05 10:00:00", off: "+08:00", lat: 1, lon: 1))
    let inferredPlace = input(3, claim("2019:05:05 11:00:00", off: "+08:00"))   // takes #2's place by same-day
    let m: [Int: Manual.Entry] = [1: .init(day: "2018:03:04", lat: 1.29, lon: 103.85),
                                  2: .init(day: "2000:01:01", lat: 5, lon: 5),
                                  3: .init(day: nil, lat: 31.2, lon: 121.5)]
    let (r, st) = Resolver.resolve([noDate, exif, inferredPlace], manual: m)
    let one = r.first { $0.clusterID == 1 }!, two = r.first { $0.clusterID == 2 }!, three = r.first { $0.clusterID == 3 }!
    eq("an entered day replaces a file date", one.localTime, "2018:03:04 12:00:00")
    eq("and says whose it is", one.timeSource, "you entered the day")
    eq("an entered place fills a gap", one.placeSource, "you entered it")
    eq("an entry never overrules EXIF", two.localTime, "2019:05:05 10:00:00")
    eq("or measured GPS", two.placeSource, "measured")
    eq("but replaces a worked-out place", three.lat, 31.2)
    eq("counted", [st.timeEntered, st.placeEntered], [1, 2])

    // stored by content hash, through the real catalog
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-man-\(UUID().uuidString)/c.sqlite")
    guard let c = try? Catalog(url: tmp) else { check("opens", false); return }
    defer { try? FileManager.default.removeItem(at: tmp.deletingLastPathComponent()) }
    try? c.transaction { try c.run("""
        INSERT INTO source(id, path, added_at) VALUES(1,'/x',0);
        INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256, width, height, state)
          VALUES(1,1,'/x/a.jpg','a.jpg',10,1700000000,'image','sa',10,10,'extracted'),
                (2,1,'/x/b.jpg','b.jpg',10,1700000000,'image','sb',10,10,'extracted');
        """) }
    _ = try? Pipeline.cluster(c, radius: 0); _ = try? Pipeline.resolve(c)
    let ids = Manual.rows(c, .either).map(\.id)
    eq("both appear as needing a date and place", ids.count, 2)
    Manual.set(c, clusters: ids, day: "2015:08:01")
    Manual.set(c, clusters: [ids[0]], lat: 40.0, lon: 116.0)
    _ = try? Pipeline.resolve(c)
    eq("the batch got its day", Manual.rows(c, .date).count, 0)
    eq("one still lacks a place", Manual.rows(c, .place).count, 1)
    eq("both are listed as filled in", Manual.rows(c, .entered).count, 2)
    // accepting a worked-out place: a fact of its own, read as chosen, not typed
    Manual.confirm(c, places: [(cluster: ids[1], lat: 38.7, lon: -9.1)])
    let accepted = Manual.load(c)[ids[1]]
    eq("an accepted place is stored as confirmed", accepted?.confirmed, true)
    eq("and listed among what you settled", Manual.rows(c, .entered).count, 2)
    Manual.set(c, clusters: [ids[1]], lat: 40.0, lon: 116.0)
    eq("typing a place over it makes it an entry again", Manual.load(c)[ids[1]]?.confirmed, false)
    Manual.set(c, clusters: ids, clearDay: true, clearPlace: true)
    _ = try? Pipeline.resolve(c)
    eq("clearing restores the gap", Manual.rows(c, .date).count, 2)
    eq("and leaves nothing stored", c.scalarInt("SELECT COUNT(*) FROM manual_fact;"), 0)
    // what a merged copy would write for an entered day
    let t = Act.tags(isVideo: false, local: "2015:08:01 12:00:00", offset: nil, zoneSource: "none",
                     timeSource: "you entered the day", lat: 40, lon: 116, placeSource: "you entered it",
                     fileHasGPS: false, options: .init())
    eq("the entered day is written, at noon", t["EXIF:DateTimeOriginal"], "2015:08:01 12:00:00")
    eq("and the entered place", t["EXIF:GPSLatitude"], "40.0000000")
}

func testSnapshot() {
    print("\nundo: one snapshot for every choice")
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-undo-\(UUID().uuidString)/c.sqlite")
    guard let c = try? Catalog(url: tmp) else { check("opens", false); return }
    defer { try? FileManager.default.removeItem(at: tmp.deletingLastPathComponent()) }
    try? c.transaction { try c.run("""
        INSERT INTO source(id, path, added_at, exclude) VALUES(1, '/x', 0, 'Screenshots');
        INSERT INTO zone_pick VALUES(18000, '+08:00', 1);
        INSERT INTO pair_decision VALUES('a', 'b', 1, 1);
        INSERT INTO keeper VALUES('k', 1);
        INSERT INTO zone_fix(sha, utc_offset, chosen_at) VALUES('z', '+08:00', 1);
        INSERT INTO manual_fact(sha, day, lat, lon, set_at) VALUES('m', '2015:08:01', 1.29, 103.85, 1);
        INSERT INTO place_rule(folder, lat, lon, label, created) VALUES('Trip', 1.5, 2.5, 'it''s here', 1);
        INSERT INTO setting VALUES('radius', '4');
        """) }
    func state() -> String {
        ["zone_pick", "pair_decision", "keeper", "zone_fix", "manual_fact", "place_rule", "setting"].map { t in
            var rows: [String] = []
            if let st = try? c.prepare("SELECT * FROM \(t) ORDER BY 1;") {
                while st.step() { rows.append((0..<8).map { st.text(Int32($0)) ?? "∅" }.joined(separator: "|")) }
                st.finalize()
            }
            return t + ":" + rows.joined(separator: ";")
        }.joined(separator: "\n") + "\nexclude:" + (c.setting("x") ?? "") + String(c.scalarInt("SELECT length(exclude) FROM source;"))
    }
    let before = state()
    guard let snap = try? Snapshot.take(c) else { check("a snapshot can be taken", false); return }
    try? c.transaction { try c.run("""
        DELETE FROM zone_pick; UPDATE keeper SET sha='changed'; DELETE FROM manual_fact;
        INSERT INTO place_rule(folder, lat, lon, label, created) VALUES('Other', 0, 0, 'x', 2);
        UPDATE setting SET value='8'; UPDATE source SET exclude = NULL;
        """) }
    check("the change took", state() != before)
    snap.apply(c)
    eq("restoring the snapshot restores every choice exactly", state(), before)
    eq("quotes in a value survive", c.scalarInt("SELECT COUNT(*) FROM place_rule WHERE label = 'it''s here';"), 1)
    eq("and the source's exclusions", c.scalarInt("SELECT COUNT(*) FROM source WHERE exclude = 'Screenshots';"), 1)
}

func testTidy() {
    print("\ntidy in place")
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-tidy-\(UUID().uuidString)")
    let src = dir.appendingPathComponent("src"), fakeTrash = dir.appendingPathComponent("trash")
    let lib = dir.appendingPathComponent("My.photoslibrary/originals")
    for d in [src, fakeTrash, lib] { try? FileManager.default.createDirectory(at: d, withIntermediateDirectories: true) }
    defer { try? FileManager.default.removeItem(at: dir) }
    writeJPEG(src.appendingPathComponent("a.jpg"), seed: 1)
    try? FileManager.default.copyItem(at: src.appendingPathComponent("a.jpg"), to: src.appendingPathComponent("a copy.jpg"))
    try? FileManager.default.copyItem(at: src.appendingPathComponent("a.jpg"), to: src.appendingPathComponent("a copy 2.jpg"))
    writeJPEG(lib.appendingPathComponent("L.jpg"), seed: 2)
    try? FileManager.default.copyItem(at: lib.appendingPathComponent("L.jpg"), to: lib.appendingPathComponent("L2.jpg"))
    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction { try c.run("INSERT INTO source(path, added_at) VALUES('\(src.path)',0),('\(lib.path)',0);") }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2); _ = try? Pipeline.cluster(c, radius: 4)
    let plan = Tidy.plan(c)
    eq("two extra copies to tidy", plan.candidates.count, 2)
    eq("nothing inside a Photos library is touched", plan.inPhotosLibrary, 1)
    var trashed: [URL] = []
    let mover: (URL) throws -> URL = { u in
        let d = fakeTrash.appendingPathComponent(u.lastPathComponent)
        try FileManager.default.moveItem(at: u, to: d); trashed.append(d); return d
    }
    // the last copy is never moved: change the kept one first and nothing may go
    let kept = c.scalarInt("SELECT COUNT(*) FROM file;")
    let keptPath: String = {
        guard let st = try? c.prepare("SELECT f.path FROM member m JOIN file f ON f.id=m.file_id WHERE m.role='canonical' AND f.path LIKE '%/src/%';") else { return "" }
        defer { st.finalize() }; return st.step() ? (st.text(0) ?? "") : ""
    }()
    let original = FileManager.default.contents(atPath: keptPath)
    try? Data("changed".utf8).write(to: URL(fileURLWithPath: keptPath))
    var r = Tidy.run(c, trash: mover)
    eq("with its kept copy changed, nothing is trashed", r.moved, 0)
    try? original?.write(to: URL(fileURLWithPath: keptPath))
    r = Tidy.run(c, trash: mover)
    eq("the extra copies go to the Trash", r.moved, 2)
    check("and the kept copy stays", FileManager.default.fileExists(atPath: keptPath))
    eq("each move is recorded", c.scalarInt("SELECT COUNT(*) FROM trashed;"), 2)
    eq("tidying again finds nothing more", Tidy.plan(c).candidates.count, 0)
    // a crash after a move, before it was recorded: the row waits with no Trash location
    try? c.transaction { try c.run("UPDATE trashed SET trash_path = '' WHERE file_id = (SELECT MIN(file_id) FROM trashed);") }
    let back = Tidy.restore(c, trashFolder: { _ in fakeTrash })
    eq("restore puts them back, one found in the Trash by its hash", back.restored, 2)
    eq("where they were", (try? FileManager.default.contentsOfDirectory(atPath: src.path))?.count, 3)
    // a crash before the move: the row is dropped, the file never left
    try? c.transaction { try c.run("INSERT INTO trashed(file_id, sha, original, trash_path, at) SELECT id, sha256, path, '', 0 FROM file WHERE path LIKE '%a copy.jpg';") }
    Tidy.reconcile(c, trashFolder: { _ in fakeTrash })
    eq("a move that never happened is forgotten", c.scalarInt("SELECT COUNT(*) FROM trashed;"), 0)
    _ = kept
}

func testKeeper() {
    print("\nwhich copy is kept")
    let fm = FileManager.default
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-keep-\(UUID().uuidString)")
    let src = dir.appendingPathComponent("src"), fakeTrash = dir.appendingPathComponent("trash")
    for d in [src, fakeTrash] { try? fm.createDirectory(at: d, withIntermediateDirectories: true) }
    defer { try? fm.removeItem(at: dir) }

    // is the file all there?
    let whole = dir.appendingPathComponent("whole.jpg")
    writeScene(whole, seed: 7, side: 480, quality: 0.9, subjectAt: 0.3)
    let bytes = fm.contents(atPath: whole.path) ?? Data()
    eq("a whole JPEG is whole", Integrity.check(bytes), true)
    eq("one cut at 97% is not", Integrity.check(bytes.prefix(bytes.count * 97 / 100)), false)
    eq("nor one cut in half", Integrity.check(bytes.prefix(bytes.count / 2)), false)
    eq("zero padding after the end is harmless", Integrity.check(bytes + Data(repeating: 0, count: 5000)), true)
    eq("so is a clip appended to it, as a motion photo has",
       Integrity.check(bytes + Data([0, 0, 0, 24]) + Data("ftypmp42".utf8) + Data(repeating: 7, count: 9000)), true)
    let png = dir.appendingPathComponent("whole.png")
    if let s = CGImageSourceCreateWithURL(whole as CFURL, nil), let im = CGImageSourceCreateImageAtIndex(s, 0, nil),
       let d = CGImageDestinationCreateWithURL(png as CFURL, "public.png" as CFString, 1, nil) {
        CGImageDestinationAddImage(d, im, nil); CGImageDestinationFinalize(d)
    }
    let pb = fm.contents(atPath: png.path) ?? Data()
    eq("a whole PNG is whole", Integrity.check(pb), true)
    eq("a cut PNG is not", Integrity.check(pb.prefix(pb.count * 9 / 10)), false)
    eq("a format it does not know is not judged", Integrity.check(Data("II*\0 some tiff bytes here".utf8)), nil)

    // the ranking: a damaged file never beats a whole one, however many pixels it claims
    let rk = Clusterer.cluster([
        .init(id: 1, sha: "a", pixel: "p", dhash: 1, bytes: 9000, width: 400, height: 400, thumb: detailed(1), damaged: true),
        .init(id: 2, sha: "b", pixel: "p", dhash: 1, bytes: 5000, width: 300, height: 300, thumb: detailed(1)),
    ], radius: 4)
    eq("a whole copy is kept over a larger one cut short", rk.groups.first.map { $0.canonical }, 1)

    // end to end: the truncated original and its whole, smaller re-save
    writeScene(src.appendingPathComponent("big.jpg"), seed: 7, side: 480, quality: 0.9, subjectAt: 0.3)
    writeScene(src.appendingPathComponent("small.jpg"), seed: 7, side: 360, quality: 0.9, subjectAt: 0.3)
    if let b = fm.contents(atPath: src.appendingPathComponent("big.jpg").path) {
        try? b.prefix(b.count * 97 / 100).write(to: src.appendingPathComponent("big.jpg"))
    }
    // and a pair where only the extra carries the date
    writeScene(src.appendingPathComponent("bare.jpg"), seed: 9, side: 480, quality: 0.9, subjectAt: 0.6)
    writeScene(src.appendingPathComponent("dated.jpg"), seed: 9, side: 360, quality: 0.9, subjectAt: 0.6, exifDate: "2020:02:02 10:00:00")
    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                         st.bind(1, src.path).done(); st.finalize() }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2); _ = try? Pipeline.cluster(c, radius: 4)
    func role(_ name: String) -> String? {
        guard let st = try? c.prepare("SELECT m.role FROM member m JOIN file f ON f.id = m.file_id WHERE f.path LIKE ?;") else { return nil }
        defer { st.finalize() }; st.bind(1, "%/" + name); return st.step() ? st.text(0) : nil
    }
    eq("the catalog records the cut file", c.scalarInt("SELECT COUNT(*) FROM file WHERE intact = 0;"), 1)
    // The grey band below the cut is a difference in one place, so the pair is put
    // to the person rather than merged; they say it is one photograph.
    func fid(_ name: String) -> Int { c.scalarInt("SELECT id FROM file WHERE path LIKE '%/\(name)';") }
    Pipeline.decide(c, fid("big.jpg"), fid("small.jpg"), same: true)
    _ = try? Pipeline.cluster(c, radius: 4)
    eq("the pair is still one photograph", c.scalarInt("SELECT COUNT(*) FROM cluster WHERE size = 2;"), 2)
    eq("the whole re-save is kept", role("small.jpg"), "canonical")
    eq("the cut original is the extra", role("big.jpg"), "duplicate")
    // a catalog from before the check: the column is empty, and is filled on the next read
    try? c.transaction { try c.run("UPDATE file SET intact = NULL;") }
    _ = Ingest.extract(c, workers: 2)
    eq("an older catalog is checked once", c.scalarInt("SELECT COUNT(*) FROM file WHERE intact IS NULL;"), 0)
    eq("with the same answer", c.scalarInt("SELECT COUNT(*) FROM file WHERE intact = 0;"), 1)

    // tidying moves files and rewrites none: an extra with the only date stays
    eq("the larger copy without a date is kept", role("bare.jpg"), "canonical")
    let plan = Tidy.plan(c)
    eq("the extra holding the only date is not a candidate", plan.richer, 1)
    eq("the other extra is", plan.candidates.count, 1)
    eq("and is known to be a look-alike, not identical", plan.candidates.first?.identical, false)
    let r = Tidy.run(c, trash: { u in
        let d = fakeTrash.appendingPathComponent(u.lastPathComponent); try fm.moveItem(at: u, to: d); return d })
    eq("one file goes to the Trash", r.moved, 1)
    check("the dated copy is still in its folder", fm.fileExists(atPath: src.appendingPathComponent("dated.jpg").path))
}

/// Bytes in regular files under a folder.
func bytesUnder(_ dir: URL) -> Int {
    var n = 0
    if let e = FileManager.default.enumerator(at: dir, includingPropertiesForKeys: [.fileSizeKey, .isRegularFileKey]) {
        for case let u as URL in e {
            let v = try? u.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey])
            if v?.isRegularFile == true, !u.lastPathComponent.hasPrefix("c.sqlite") { n += v?.fileSize ?? 0 }
        }
    }
    return n
}

func testMove() {
    print("\nmoving into a clean library")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let fm = FileManager.default
    func jpgs(_ d: URL) -> [String] {
        ((try? fm.subpathsOfDirectory(atPath: d.path)) ?? []).filter { $0.hasSuffix(".jpg") }.sorted()
    }
    func setUp(_ name: String) -> (dir: URL, src: URL, out: URL, c: Catalog)? {
        let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-move-\(name)-\(UUID().uuidString)")
        let src = dir.appendingPathComponent("src"), out = dir.appendingPathComponent("out")
        try? fm.createDirectory(at: src, withIntermediateDirectories: true)
        writeJPEG(src.appendingPathComponent("a.jpg"), seed: 61, side: 240, exifDate: "2022:03:01 09:00:00")
        try? fm.copyItem(at: src.appendingPathComponent("a.jpg"), to: src.appendingPathComponent("a copy.jpg"))
        writeJPEG(src.appendingPathComponent("b.jpg"), seed: 62, side: 240)                 // undated: nothing to write
        writeScene(src.appendingPathComponent("s1.jpg"), seed: 63, side: 480, quality: 0.9, subjectAt: 0.4, exifDate: "2022:03:02 09:00:00")
        writeScene(src.appendingPathComponent("s2.jpg"), seed: 63, side: 360, quality: 0.9, subjectAt: 0.4, exifDate: "2022:03:02 09:00:00")
        guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { return nil }
        try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                             st.bind(1, src.path).done(); st.finalize() }
        _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        return (dir, src, out, c)
    }

    // originals to the Trash, put back, then Undo: everything where it was (found
    // driving the app on real photographs: Undo left the look-alikes parked)
    do {
        guard let (dir, src, out, c) = setUp("trash-undo") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        let trash = dir.appendingPathComponent("trash")
        try? fm.createDirectory(at: trash, withIntermediateDirectories: true)
        let toTrash: (URL) throws -> URL = { u in
            let d = trash.appendingPathComponent(UUID().uuidString + "-" + u.lastPathComponent)
            try fm.moveItem(at: u, to: d); return d
        }
        let before = jpgs(src)
        let r = try? Act.run(c, root: out.path, mode: Act.Mode(move: true, removal: .trash), workers: 2,
                             trash: toTrash, trashFolder: { _ in trash })
        eq("moved: the source is empty", jpgs(src), [])
        eq("one look-alike parked", r?.parked, 1)
        let back = Tidy.restore(c, trashFolder: { _ in trash })
        eq("every original comes back from the Trash", back.restored, 3)
        let u = Act.undo(c, root: out.path)
        eq("the rewritten copies are removed, their originals being back", u.removed, 2)
        eq("the renamed one moves back", u.movedBack, 1)
        eq("the look-alike is put back too", u.unparked, 1)
        eq("the source is exactly as it was", jpgs(src), before)
        eq("the library is empty", jpgs(out), [])
        check("and the parked folder is gone", !fm.fileExists(atPath: Act.parkFolder(Act.canonicalRoot(out.path))))
        eq("no parked record is left", c.scalarInt("SELECT COUNT(*) FROM parked;"), 0)
    }

    // removing originals once their copy is verified
    do {
        guard let (dir, src, out, c) = setUp("delete") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        eq("three photographs from five files", c.scalarInt("SELECT COUNT(*) FROM cluster;"), 3)
        let before = bytesUnder(dir)
        let mode = Act.Mode(move: true, removal: .delete)
        let sp = Act.space(c, root: out.path, mode: mode, workers: 2)
        check("moving asks for far less room than the library's size", sp.need < 600_000_000, "need \(sp.need)")
        let r = try? Act.run(c, root: out.path, mode: mode, workers: 2)
        eq("the identical extra goes first", r?.extras.moved, 1)
        eq("the look-alike is moved beside the library for a person to check", r?.parked, 1)
        let parkDir = URL(fileURLWithPath: Act.parkFolder(Act.canonicalRoot(out.path)))
        eq("named after the photograph it resembles", jpgs(parkDir).first.map { $0.hasSuffix(" ~ s2.jpg") && $0.hasPrefix("20220302_090000") }, true)
        check("and is byte for byte the file it was", jpgs(parkDir).first.flatMap { Extractor.shaOfFile(parkDir.appendingPathComponent($0).path) }
              == c.scalarText("SELECT sha256 FROM file WHERE path LIKE '%/s2.jpg';"))
        eq("two photographs are written with their dates", r?.written, 2)
        eq("the one with nothing to write is renamed into place", r?.moved, 1)
        eq("both originals leave once their copies are verified", r?.released, 2)
        eq("nothing failed", r?.failed, 0)
        eq("the clean library has the three photographs", jpgs(out).count, 3)
        eq("the source holds no photographs", jpgs(src), [])
        check("the space in use did not grow", bytesUnder(dir) <= before, "\(before) → \(bytesUnder(dir))")
        check("every file in the library still decodes",
              jpgs(out).allSatisfy { Extractor.extract(out.appendingPathComponent($0), isImage: true)?.pixelHash != nil })

        let r2 = try? Act.run(c, root: out.path, mode: mode, workers: 2)
        eq("running again writes nothing twice", (r2?.written ?? 0) + (r2?.moved ?? 0), 0)
        eq("the library is unchanged", jpgs(out).count, 3)

        // the catalog still lists originals that are no longer there: removing "what was
        // written" now must not remove the only copies
        let u = Act.undo(c, root: out.path)
        eq("undo removes nothing whose original is gone", u.removed, 0)
        eq("the file that was only renamed goes back where it was", u.movedBack, 1)
        check("under its own name", fm.fileExists(atPath: src.appendingPathComponent("b.jpg").path))
        eq("the two rewritten ones stay: they are the photographs now", u.onlyCopies, 2)
        eq("the look-alike stays parked: the photograph it resembles is gone for good", u.stillParked, 1)
        eq("so nothing is put back", u.unparked, 0)
        eq("and are still on disk", jpgs(out).count, 2)

        // a rescan forgets the originals; saving again keeps what is there
        _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        let r3 = try? Act.run(c, root: out.path, mode: mode, workers: 2)
        eq("after a rescan the moved files are only copies", r3?.onlyCopies, 2)
        eq("and the parked look-alike has not come in as a photograph of its own", jpgs(out).filter { $0.contains("_2.") }, [])
        eq("and the returned file moves in again", r3?.moved, 1)
        eq("three photographs, none lost", jpgs(out).count, 3)
    }

    // sending originals to the Trash
    do {
        guard let (dir, src, out, c) = setUp("trash") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        let bin = dir.appendingPathComponent("bin")
        try? fm.createDirectory(at: bin, withIntermediateDirectories: true)
        let toBin: (URL) throws -> URL = { u in
            let d = bin.appendingPathComponent(UUID().uuidString + "-" + u.lastPathComponent)
            try fm.moveItem(at: u, to: d); return d
        }
        let r = try? Act.run(c, root: out.path, mode: Act.Mode(move: true, removal: .trash, lookAlikes: true),
                             workers: 2, trash: toBin, trashFolder: { _ in bin })
        eq("both extras go, the look-alike once its kept copy is verified", r?.extras.moved, 2)
        eq("and both rewritten originals", r?.released, 2)
        eq("four files are in the Trash", (try? fm.contentsOfDirectory(atPath: bin.path))?.count, 4)
        eq("each recorded, so it can be put back", c.scalarInt("SELECT COUNT(*) FROM trashed WHERE trash_path != '';"), 4)
        eq("the source holds no photographs", jpgs(src), [])
        let back = Tidy.restore(c, trashFolder: { _ in bin })
        eq("putting back returns all four", back.restored, 4)
        eq("to where they were", jpgs(src), ["a copy.jpg", "a.jpg", "s1.jpg", "s2.jpg"])
        eq("and the library is untouched by that", jpgs(out).count, 3)
    }

    // nothing leaves an Apple Photos library
    do {
        let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-move-lib-\(UUID().uuidString)")
        let lib = dir.appendingPathComponent("My.photoslibrary/originals"), out = dir.appendingPathComponent("out")
        try? fm.createDirectory(at: lib, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(lib.appendingPathComponent("L.jpg"), seed: 71, side: 240, exifDate: "2022:05:01 09:00:00")
        try? fm.copyItem(at: lib.appendingPathComponent("L.jpg"), to: lib.appendingPathComponent("L2.jpg"))
        writeJPEG(lib.appendingPathComponent("U.jpg"), seed: 72, side: 240)
        guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
        try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                             st.bind(1, lib.path).done(); st.finalize() }
        _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        let r = try? Act.run(c, root: out.path, mode: Act.Mode(move: true, removal: .delete, lookAlikes: true), workers: 2)
        eq("from a Photos library, photographs are copied", (r?.written ?? 0), 2)
        eq("none is renamed out of it", r?.moved, 0)
        eq("none is removed from it", (r?.released ?? 0) + (r?.extras.moved ?? 0), 0)
        eq("its three files are all still there", jpgs(lib).count, 3)
    }
}

func testSaveRules() {
    print("\nwhere a clean library may go, and what a second save may remove")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let fm = FileManager.default
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-rules-\(UUID().uuidString)")
    let src = dir.appendingPathComponent("Photos"), out = dir.appendingPathComponent("out"), out2 = dir.appendingPathComponent("out2")
    try? fm.createDirectory(at: src, withIntermediateDirectories: true)
    defer { try? fm.removeItem(at: dir) }
    writeScene(src.appendingPathComponent("big.jpg"), seed: 81, side: 480, quality: 0.9, subjectAt: 0.4, exifDate: "2022:06:01 09:00:00")
    writeScene(src.appendingPathComponent("small.jpg"), seed: 81, side: 360, quality: 0.9, subjectAt: 0.4, exifDate: "2022:06:01 09:00:00")
    writeJPEG(src.appendingPathComponent("z.jpg"), seed: 82, side: 240, exifDate: "2022:06:02 09:00:00")
    guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { check("opens", false); return }
    try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                         st.bind(1, src.path).done(); st.finalize() }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
    _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
    func refused(_ root: String) -> String {
        do { try Act.check(c, root: Act.canonicalRoot(root)); return "allowed" }
        catch Act.Refusal.insideSource { return "inside" } catch Act.Refusal.containsSource { return "contains" }
        catch Act.Refusal.otherLibrary { return "other" } catch { return "\(error)" }
    }
    func jpgs(_ d: URL) -> [String] {
        ((try? fm.subpathsOfDirectory(atPath: d.path)) ?? []).filter { $0.hasSuffix(".jpg") }.sorted()
    }

    // audit R6: the same folder, spelled another way
    eq("a destination inside a source is refused", refused(src.path + "/clean"), "inside")
    let link = dir.appendingPathComponent("shortcut")
    try? fm.createSymbolicLink(at: link, withDestinationURL: src)
    eq("so is one reached through a link", refused(link.path + "/clean"), "inside")
    let caseOnly = dir.appendingPathComponent("PHOTOS")
    if fm.fileExists(atPath: caseOnly.path) {           // a case-insensitive disk, as most Macs have
        eq("and one spelled in another case", refused(caseOnly.path + "/clean"), "inside")
    }
    let holder = dir.appendingPathComponent("holder"), inner = holder.appendingPathComponent("inner")
    try? fm.createDirectory(at: holder, withIntermediateDirectories: true)
    try? fm.createSymbolicLink(at: inner, withDestinationURL: src)
    try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,1);")
                         st.bind(1, inner.path).done(); st.finalize() }
    check("a destination holding a source is refused", refused(dir.path) != "allowed")
    try? c.transaction { try c.run("DELETE FROM source WHERE added_at = 1;") }
    try? fm.removeItem(at: holder)
    eq("a folder beside the source is fine", refused(out.path), "allowed")
    // an interrupted Undo leaves the folders it emptied: they are not "files already there"
    try? fm.createDirectory(at: out.appendingPathComponent("2022/06"), withIntermediateDirectories: true)
    eq("empty folders do not make a destination occupied", refused(out.path), "allowed")
    try? Data("x".utf8).write(to: out.appendingPathComponent("2022/06/mine.txt"))
    check("a file of the person's own does", refused(out.path).contains("already has files"))
    try? fm.removeItem(at: out)

    eq("two photographs are saved", (try? Act.run(c, root: out.path, workers: 2))?.written, 2)
    let first = jpgs(out)

    // audit D10: a second destination is not allowed to wipe the first one's record
    eq("a second destination is refused", refused(out2.path), "other")
    eq("and the first library's record is whole", c.scalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 2)
    let r2 = try? Act.run(c, root: out2.path, replacing: true, workers: 2)
    eq("with the person's word a new library is started", r2?.written, 2)
    eq("the first library's files are not touched", jpgs(out), first)
    eq("and it is no longer tracked", c.scalarInt("SELECT COUNT(*) FROM output WHERE root != '\(Act.canonicalRoot(out2.path))';"), 0)

    // audit D9: a keeper change whose replacement cannot be written must not take the
    // photograph out of the library
    let small = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/small.jpg';")
    let big = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/big.jpg';")
    Pipeline.keep(c, small, siblings: [small, big])
    _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
    let smallBytes = fm.contents(atPath: src.appendingPathComponent("small.jpg").path)
    try? fm.removeItem(at: src.appendingPathComponent("small.jpg"))      // the new keeper cannot be read
    let r3 = try? Act.run(c, root: out2.path, workers: 2)
    eq("the replacement fails", r3?.failed, 1)
    eq("and the copy it would have replaced is held back, not deleted", r3?.heldBack, 1)
    eq("so the library still has both photographs", jpgs(out2).count, 2)
    check("one of them set aside under its marker", jpgs(out2).contains { $0.contains(Act.retiredMarker) })
    // the keeper comes back: the replacement is written, the old copy goes, the name is reused
    try? smallBytes?.write(to: src.appendingPathComponent("small.jpg"))
    let r4 = try? Act.run(c, root: out2.path, workers: 2)
    eq("once it can be written it is", r4?.written, 1)
    eq("nothing is held back any more", r4?.heldBack, 0)
    eq("the library has one file per photograph again", jpgs(out2).count, 2)
    check("under plain names", !jpgs(out2).contains { $0.contains(Act.retiredMarker) || $0.contains("_2.") }, "\(jpgs(out2))")

    // audit D6: one file under two names is not two copies
    let twin = src.appendingPathComponent("z twin.jpg")
    try? fm.linkItem(at: src.appendingPathComponent("z.jpg"), to: twin)
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2); _ = try? Pipeline.cluster(c, radius: 4)
    let bin = dir.appendingPathComponent("bin"); try? fm.createDirectory(at: bin, withIntermediateDirectories: true)
    let tr = Tidy.run(c, trash: { u in let d = bin.appendingPathComponent(u.lastPathComponent); try fm.moveItem(at: u, to: d); return d })
    check("a second name for the kept file is not removed as its duplicate",
          tr.reasons.contains { $0.contains("another name") }, "\(tr)")
    check("both names are still there", fm.fileExists(atPath: twin.path) && fm.fileExists(atPath: src.appendingPathComponent("z.jpg").path))
}

func testVideoDates() {
    print("\nvideo dates")
    guard let ffmpeg = ["/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg"].first(where: FileManager.default.isExecutableFile) else {
        print("    (ffmpeg not installed — skipped)"); return
    }
    let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-vid-\(UUID().uuidString)")
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: dir) }
    func clip(_ name: String, _ meta: [String]) -> URL {
        let u = dir.appendingPathComponent(name)
        let p = Process(); p.executableURL = URL(fileURLWithPath: ffmpeg)
        p.arguments = ["-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=24:duration=2"] + meta
            + ["-c:v", "libx264", "-pix_fmt", "yuv420p", u.path]
        try? p.run(); p.waitUntilExit()
        return u
    }
    // as an Android phone, a GoPro or a drone writes it: the container's date and nothing else
    let plain = VideoExtractor.extract(clip("android.mp4", ["-metadata", "creation_time=2020-05-05T10:00:00Z"]))
    eq("a clip with only a container date is dated by it (audit R1)",
       plain?.utcInstant, Resolver.epoch("2020:05:05 10:00:00", "+00:00"))
    eq("that is an instant, not a wall clock", plain?.capturedAt, nil)
    let none = VideoExtractor.extract(clip("bare.mp4", []))
    eq("a clip with no date at all has none", none?.utcInstant, nil)
}

func testReview3() {
    print("\nwhat the second independent review found")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let fm = FileManager.default
    func jpgs(_ d: URL) -> [String] {
        ((try? fm.subpathsOfDirectory(atPath: d.path)) ?? []).filter { $0.lowercased().hasSuffix(".jpg") }.sorted()
    }
    func fresh(_ name: String) -> (dir: URL, src: URL, out: URL, c: Catalog)? {
        let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-r3-\(name)-\(UUID().uuidString)")
        let src = dir.appendingPathComponent("src")
        try? fm.createDirectory(at: src, withIntermediateDirectories: true)
        guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { return nil }
        try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                             st.bind(1, src.path).done(); st.finalize() }
        return (dir, src, dir.appendingPathComponent("out"), c)
    }
    func analyse(_ c: Catalog) {
        _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
    }
    let del = Act.Mode(move: true, removal: .delete)

    // 1. a new card reuses the names of photographs already moved
    do {
        guard let (dir, src, out, c) = fresh("reuse") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(src.appendingPathComponent("IMG_0001.JPG"), seed: 201, side: 240)
        writeJPEG(src.appendingPathComponent("IMG_0002.JPG"), seed: 202, side: 240, exifDate: "2021:05:06 10:11:12")
        analyse(c)
        _ = try? Act.run(c, root: out.path, mode: del, workers: 2)
        let moved = jpgs(out)
        eq("two photographs are moved", moved.count, 2)
        let shas = moved.map { Extractor.shaOfFile(out.appendingPathComponent($0).path) }
        writeJPEG(src.appendingPathComponent("IMG_0001.JPG"), seed: 301, side: 240)
        writeJPEG(src.appendingPathComponent("IMG_0002.JPG"), seed: 302, side: 240, exifDate: "2022:01:01 01:01:01")
        let u = Act.undo(c, root: out.path)
        eq("undo does not take a new file at the old path for the original", u.removed, 0)
        eq("both moved photographs are still in the library", moved.map { Extractor.shaOfFile(out.appendingPathComponent($0).path) }, shas)
        // and without Undo: a rescan and another save
        analyse(c)
        let r = try? Act.run(c, root: out.path, mode: del, workers: 2)
        check("the earlier photographs survive a second move", moved.allSatisfy { fm.fileExists(atPath: out.appendingPathComponent($0).path) })
        eq("and the new card's two are added", (r?.written ?? 0) + (r?.moved ?? 0), 2)
        eq("four photographs in the library", jpgs(out).count, 4)
    }

    // 2. a destination that is a link into a source
    do {
        guard let (dir, src, _, c) = fresh("link") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        try? fm.createDirectory(at: src.appendingPathComponent("clean"), withIntermediateDirectories: true)
        writeJPEG(src.appendingPathComponent("a.jpg"), seed: 211, side: 240)
        let link = dir.appendingPathComponent("outlink")
        try? fm.createSymbolicLink(at: link, withDestinationURL: src.appendingPathComponent("clean"))
        analyse(c)
        var refused = false
        do { try Act.check(c, root: Act.canonicalRoot(link.path)) } catch Act.Refusal.insideSource { refused = true } catch {}
        check("a link whose target is inside a source is refused", refused)
        check("and a move through it does nothing", (try? Act.run(c, root: link.path, mode: del, workers: 2)) == nil
              && fm.fileExists(atPath: src.appendingPathComponent("a.jpg").path))
    }

    // 3. files that share only their first frame are not identical
    do {
        guard let (dir, src, out, c) = fresh("frames") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        func gif(_ name: String, frames: Int) {
            guard let d = CGImageDestinationCreateWithURL(src.appendingPathComponent(name) as CFURL, "com.compuserve.gif" as CFString, frames, nil) else { return }
            for i in 0..<frames {
                let ctx = CGContext(data: nil, width: 200, height: 150, bitsPerComponent: 8, bytesPerRow: 0,
                                    space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
                ctx.setFillColor(CGColor(red: 0.2, green: 0.4, blue: 0.7, alpha: 1)); ctx.fill(CGRect(x: 0, y: 0, width: 200, height: 150))
                ctx.setFillColor(CGColor(red: 1, green: 1, blue: 0, alpha: 1)); ctx.fill(CGRect(x: 20, y: 30, width: 60, height: 40))
                if i > 0 { ctx.setFillColor(CGColor(red: 1, green: 0, blue: 0, alpha: 1)); ctx.fill(CGRect(x: 100 + i * 5, y: 80, width: 30, height: 30)) }
                CGImageDestinationAddImage(d, ctx.makeImage()!, nil)
            }
            CGImageDestinationFinalize(d)
        }
        gif("long.gif", frames: 8); gif("short.gif", frames: 2)
        analyse(c)
        let plan = Tidy.plan(c, rewriting: true)
        if plan.candidates.count == 1 {
            eq("two animations that only start alike are not identical", plan.candidates.first?.identical, false)
            let r = try? Act.run(c, root: out.path, mode: del, workers: 2)
            eq("so a move deletes neither", r?.extras.moved, 0)
            let all = ((try? fm.subpathsOfDirectory(atPath: dir.path)) ?? []).filter { $0.hasSuffix(".gif") }
            eq("both animations still exist", all.count, 2)
        } else {
            check("the two animations are not grouped at all", plan.candidates.isEmpty)
        }
    }

    // 4. the extra holding the only date goes only after the kept copy has it
    do {
        guard let (dir, src, out, c) = fresh("date") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeScene(src.appendingPathComponent("bare.jpg"), seed: 221, side: 480, quality: 0.9, subjectAt: 0.5)
        writeScene(src.appendingPathComponent("dated.jpg"), seed: 221, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:04 10:00:00")
        analyse(c)
        // the kept copy cannot be written: it vanishes before the run
        let kept = fm.contents(atPath: src.appendingPathComponent("bare.jpg").path)
        try? fm.removeItem(at: src.appendingPathComponent("bare.jpg"))
        var all = del; all.lookAlikes = true
        let r = try? Act.run(c, root: out.path, mode: all, workers: 2)
        eq("the kept copy's write fails", r?.failed, 1)
        check("and the extra with the only date is still there", fm.fileExists(atPath: src.appendingPathComponent("dated.jpg").path))
        try? kept?.write(to: src.appendingPathComponent("bare.jpg"))
        let r2 = try? Act.run(c, root: out.path, mode: all, workers: 2)
        eq("once the kept copy is written", r2?.written, 1)
        eq("the extra goes", r2?.extras.moved, 1)
        let written = jpgs(out).first.map { out.appendingPathComponent($0) }
        eq("and the library file carries its date", written.flatMap { Extractor.extract($0, isImage: true)?.capturedAt }, "2021:05:04 10:00:00")
    }

    // 5. the camera's name travels with the date
    do {
        guard let (dir, src, out, c) = fresh("camera") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeScene(src.appendingPathComponent("bare.jpg"), seed: 231, side: 480, quality: 0.9, subjectAt: 0.5)
        writeScene(src.appendingPathComponent("cam.jpg"), seed: 231, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:04 10:00:00")
        if let et = try? ExifTool() { try? et.write(src.appendingPathComponent("cam.jpg").path, ["EXIF:Make": "Acme", "EXIF:Model": "Pocket 3"]) }
        analyse(c)
        eq("the larger copy with no camera is kept", c.scalarText("SELECT f.rel_path FROM member m JOIN file f ON f.id = m.file_id WHERE m.role = 'canonical';"), "bare.jpg")
        _ = try? Act.run(c, root: out.path, workers: 2)
        let f = jpgs(out).first.flatMap { Extractor.extract(out.appendingPathComponent($0), isImage: true) }
        eq("the saved copy names the camera its other copy recorded", f?.model, "Pocket 3")
        eq("and its maker", f?.make, "Acme")
    }

    // 6. a copy set aside, then wanted again
    do {
        guard let (dir, src, out, c) = fresh("again") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeScene(src.appendingPathComponent("big.jpg"), seed: 241, side: 480, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12")
        writeScene(src.appendingPathComponent("small.jpg"), seed: 241, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12")
        analyse(c)
        _ = try? Act.run(c, root: out.path, workers: 2)
        let big = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/big.jpg';"), small = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/small.jpg';")
        Pipeline.keep(c, small, siblings: [big, small]); _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        Act.prepare(c, root: Act.canonicalRoot(out.path))            // as a run stopped before writing anything
        check("the old copy is set aside", jpgs(out).contains { $0.contains(Act.retiredMarker) })
        Pipeline.keep(c, big, siblings: [big, small]); _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        let r = try? Act.run(c, root: out.path, workers: 2)
        eq("changing back needs nothing written", r?.written, 0)
        eq("nothing is held back", r?.heldBack, 0)
        eq("and the library shows the photograph under its plain name", jpgs(out), ["2021/05/20210501_101112.jpg"])
    }

    // 7. a box that claims to be larger than any file
    var bad = Data([0, 0, 0, 20]) + Data("ftypisom".utf8) + Data(repeating: 0, count: 8)
    bad += Data([0, 0, 0, 1]) + Data("mdat".utf8) + Data([0x7F] + [UInt8](repeating: 0xFF, count: 7))
    eq("an absurd box size is a cut file, not a crash", Integrity.check(bad), false)
    var whole = Data([0, 0, 0, 20]) + Data("ftypisom".utf8) + Data(repeating: 0, count: 8)
    whole += Data([0, 0, 0, 16]) + Data("mdat".utf8) + Data(repeating: 1, count: 8)
    eq("a whole file is whole", Integrity.check(whole), true)
    eq("and stays whole with a few stray bytes after it", Integrity.check(whole + Data([10, 0, 0])), true)

    // names
    eq("an hour of one digit needs AM or PM", Names.claim("report 2021-03-04 3-10-22 final.jpg"), nil)
    eq("a downloaded copy of an epoch name is still dated", Names.claim("wx_camera_1500000000(1).jpg"),
       .utc(1500000000.0, rule: "epoch filename (UTC)"))
    eq("so is one with a space before the number", Names.claim("1500000000 (1).jpg"), .utc(1500000000.0, rule: "epoch filename (UTC)"))
    eq("a camera counter of ten digits is not a date", Names.claim("IMG_1234567890.jpg"), nil)
    eq("a TIFF called .jpg is written as a TIFF", Act.outputExtension("/x/K4.jpg", mime: "image/tiff"), "tif")
    eq("a RAW still keeps its name", Act.outputExtension("/x/K4.NEF", mime: "image/tiff"), "nef")
}

/// The review after the Chinese option: move mode, Undo, and set-aside copies.
func testReview4() {
    print("\nwhat the review after 1.0.2 found")
    guard ExifTool.locate() != nil else { print("    (exiftool not installed — skipped)"); return }
    let fm = FileManager.default
    func files(_ d: URL, _ ext: String = ".jpg") -> [String] {
        ((try? fm.subpathsOfDirectory(atPath: d.path)) ?? []).filter { $0.lowercased().hasSuffix(ext) }.sorted()
    }
    func fresh(_ name: String) -> (dir: URL, src: URL, out: URL, c: Catalog)? {
        let dir = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-r4-\(name)-\(UUID().uuidString)")
        let src = dir.appendingPathComponent("src")
        try? fm.createDirectory(at: src, withIntermediateDirectories: true)
        guard let c = try? Catalog(url: dir.appendingPathComponent("c.sqlite")) else { return nil }
        try? c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                             st.bind(1, src.path).done(); st.finalize() }
        return (dir, src, dir.appendingPathComponent("out"), c)
    }
    func analyse(_ c: Catalog) {
        _ = Ingest.scan(c); _ = Ingest.extract(c, workers: 2)
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
    }
    /// A PNG of blocks; `spot` paints one small square differently; `note` changes only metadata.
    func png(_ url: URL, base: Int = 0, spot: Bool = false, note: String? = nil) {
        let ctx = CGContext(data: nil, width: 400, height: 300, bitsPerComponent: 8, bytesPerRow: 0,
                            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
        for i in 0..<12 {
            ctx.setFillColor(CGColor(red: CGFloat(i % 3) / 3, green: CGFloat(i % 4) / 4, blue: CGFloat(i % 5) / 5, alpha: 1))
            ctx.fill(CGRect(x: (i * 37 + base) % 360, y: (i * 53 + base * 3) % 260, width: 80, height: 60))
        }
        if spot { ctx.setFillColor(CGColor(red: 1, green: 0, blue: 1, alpha: 1)); ctx.fill(CGRect(x: 200, y: 150, width: 2, height: 2)) }
        guard let d = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil) else { return }
        var props: [CFString: Any] = [:]
        if let note { props[kCGImagePropertyPNGDictionary] = [kCGImagePropertyPNGDescription: note] }
        CGImageDestinationAddImage(d, ctx.makeImage()!, props as CFDictionary)
        CGImageDestinationFinalize(d)
    }
    let del = Act.Mode(move: true, removal: .delete)

    // 1. the same fingerprint is not the same picture
    do {
        guard let (dir, src, out, c) = fresh("pixels") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        png(src.appendingPathComponent("a.png")); png(src.appendingPathComponent("a-tagged.png"), note: "tagged")
        png(src.appendingPathComponent("b.png"), base: 90); png(src.appendingPathComponent("b-spot.png"), base: 90, spot: true)
        eq("the same pixels with other metadata compare equal",
           Tidy.samePixels(src.appendingPathComponent("a.png").path, src.appendingPathComponent("a-tagged.png").path), true)
        eq("a two-pixel retouch does not", Tidy.samePixels(src.appendingPathComponent("b.png").path, src.appendingPathComponent("b-spot.png").path), false)
        analyse(c)
        // the retouch made to share the catalog's fingerprint, as a small edit can
        try? c.run("UPDATE file SET pixel_hash = (SELECT pixel_hash FROM file WHERE path LIKE '%/b.png') WHERE path LIKE '%/b-spot.png';")
        _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        let plan = Tidy.plan(c, rewriting: true)
        eq("no pair with different bytes is called identical", plan.candidates.filter(\.identical).count, 0)
        _ = try? Act.run(c, root: out.path, mode: del, workers: 2)
        let all = ((try? fm.subpathsOfDirectory(atPath: dir.path)) ?? []).filter { $0.hasSuffix(".png") }
        check("the retouched copy is set aside for a person, not removed", all.contains { $0.hasPrefix("out look-alikes to check") }, "\(all)")
        eq("four files became three: only the true twin went", all.count, 3)
    }

    // 2. an identical extra whose name holds the only date waits for its kept copy
    do {
        guard let (dir, src, out, c) = fresh("named") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        // the same picture; the copy without a date has a caption, so it is the larger
        // file and the one kept
        writeJPEG(src.appendingPathComponent("IMG_20200501_120000.jpg"), seed: 401, side: 240)
        try? fm.copyItem(at: src.appendingPathComponent("IMG_20200501_120000.jpg"), to: src.appendingPathComponent("AAA.jpg"))
        if let et = try? ExifTool() { try? et.write(src.appendingPathComponent("AAA.jpg").path, ["XMP:Description": "a caption long enough to make this the larger file"]) }
        analyse(c)
        eq("the copy without the date is the one kept", c.scalarText("SELECT f.rel_path FROM member m JOIN file f ON f.id = m.file_id WHERE m.role = 'canonical';"), "AAA.jpg")
        eq("Tidy in place refuses the extra: it would be the only record", Tidy.plan(c).richer, 1)
        let first = Tidy.run(c, removal: .delete, identicalOnly: true, rewriting: true, holdEvidence: true)
        eq("the first pass of a move leaves it", first.moved, 0)
        check("so the date is still on disk", fm.fileExists(atPath: src.appendingPathComponent("IMG_20200501_120000.jpg").path))
        let r = try? Act.run(c, root: out.path, mode: del, workers: 2)
        eq("once the kept copy is written it goes", r?.extras.moved, 1)
        eq("the library holds the photograph under its date", files(out), ["2020/05/20200501_120000.jpg"])
        check("with the date written in", files(out).first.flatMap { Extractor.extract(out.appendingPathComponent($0), isImage: true)?.capturedAt }?.hasPrefix("2020:05:01") == true)
    }

    // 3. room for a rewrite: the copy and exiftool's own file, per worker
    do {
        guard let (dir, src, out, c) = fresh("space") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(src.appendingPathComponent("a.jpg"), seed: 411, side: 240, exifDate: "2022:03:01 09:00:00")
        analyse(c)
        let size = c.scalarInt("SELECT size FROM file LIMIT 1;")
        let gone = Act.space(c, root: out.path, mode: del, workers: 3).need
        let trashed = Act.space(c, root: out.path, mode: Act.Mode(move: true, removal: .trash), workers: 3).need
        check("removing originals counts two copies per worker", gone >= size * 2 * 3 + 500_000_000, "\(gone)")
        check("sending them to the Trash counts the copy kept plus one per worker", trashed >= size + size * 3 + 500_000_000, "\(trashed)")
    }

    // 4. a move stopped, rescanned and continued: Undo still moves every photo back
    do {
        guard let (dir, src, out, c) = fresh("continue") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(src.appendingPathComponent("u1.jpg"), seed: 421, side: 240)
        writeJPEG(src.appendingPathComponent("u2.jpg"), seed: 422, side: 240)
        analyse(c)
        _ = try? Act.run(c, root: out.path, mode: del, workers: 2)
        eq("both are moved in", files(src), [])
        analyse(c)                                           // the rescan after Stop
        writeJPEG(src.appendingPathComponent("u3.jpg"), seed: 423, side: 240)
        analyse(c)
        _ = try? Act.run(c, root: out.path, mode: del, workers: 2)   // Continue moving
        let u = Act.undo(c, root: out.path)
        eq("Undo moves all three back", u.movedBack, 3)
        eq("none is called an only copy", u.onlyCopies, 0)
        eq("the source is as it was", files(src), ["u1.jpg", "u2.jpg", "u3.jpg"])
    }

    // 4b. a row that was never written is not an only copy
    do {
        guard let (dir, src, out, c) = fresh("phantom") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(src.appendingPathComponent("a.jpg"), seed: 431, side: 240, exifDate: "2022:03:01 09:00:00")
        writeJPEG(src.appendingPathComponent("b.jpg"), seed: 432, side: 240, exifDate: "2022:03:02 09:00:00")
        analyse(c)
        try? fm.removeItem(at: src.appendingPathComponent("a.jpg"))
        let r = try? Act.run(c, root: out.path, workers: 2)
        eq("the vanished source fails", r?.failed, 1)
        analyse(c)
        let r2 = try? Act.run(c, root: out.path, workers: 2)
        eq("after a rescan it is not counted as a library file", r2?.onlyCopies, 0)
        eq("one file in the library, one row for it", c.scalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 1)
    }

    // 6. a set-aside copy whose original then goes is put back under its plain name
    do {
        guard let (dir, src, out, c) = fresh("aside") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeScene(src.appendingPathComponent("big.jpg"), seed: 441, side: 480, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12")
        writeScene(src.appendingPathComponent("small.jpg"), seed: 441, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12")
        analyse(c)
        _ = try? Act.run(c, root: out.path, workers: 2)
        let big = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/big.jpg';"), small = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/small.jpg';")
        Pipeline.keep(c, small, siblings: [big, small]); _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        Act.prepare(c, root: Act.canonicalRoot(out.path))
        check("the old copy is set aside", files(out).contains { $0.contains(Act.retiredMarker) })
        try? fm.removeItem(at: src.appendingPathComponent("big.jpg"))
        analyse(c)
        let r = try? Act.run(c, root: out.path, workers: 2)
        eq("no file keeps the internal name", files(out).filter { $0.contains(Act.retiredMarker) }, [])
        eq("the set-aside copy is now an only copy", r?.onlyCopies, 1)
    }

    // 8. a copy that cannot be set aside keeps its record
    do {
        guard let (dir, src, out, c) = fresh("stuck") else { check("opens", false); return }
        defer { try? fm.setAttributes([.posixPermissions: 0o755], ofItemAtPath: out.appendingPathComponent("2021/05").path)
                try? fm.removeItem(at: dir) }
        writeScene(src.appendingPathComponent("big.jpg"), seed: 451, side: 480, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12")
        writeScene(src.appendingPathComponent("small.jpg"), seed: 451, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12")
        analyse(c)
        _ = try? Act.run(c, root: out.path, workers: 2)
        let big = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/big.jpg';"), small = c.scalarInt("SELECT id FROM file WHERE path LIKE '%/small.jpg';")
        Pipeline.keep(c, small, siblings: [big, small]); _ = try? Pipeline.cluster(c, radius: 4); _ = try? Pipeline.resolve(c)
        try? fm.setAttributes([.posixPermissions: 0o555], ofItemAtPath: out.appendingPathComponent("2021/05").path)
        Act.prepare(c, root: Act.canonicalRoot(out.path))
        eq("the rename fails, so the row stays as it was",
           c.scalarText("SELECT state || ' ' || target FROM output WHERE file_id = \(big);"), "verified 2021/05/20210501_101112.jpg")
        _ = Act.settle(c, root: Act.canonicalRoot(out.path))
        eq("and settling does not forget it", c.scalarInt("SELECT COUNT(*) FROM output WHERE file_id = \(big);"), 1)
    }

    // 9. a destination inside a source is refused before any other question
    do {
        guard let (dir, src, out, c) = fresh("order") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(src.appendingPathComponent("a.jpg"), seed: 461, side: 240, exifDate: "2022:03:01 09:00:00")
        analyse(c)
        _ = try? Act.run(c, root: out.path, workers: 2)
        var inside = false
        do { try Act.check(c, root: Act.canonicalRoot(src.appendingPathComponent("lib").path)) }
        catch Act.Refusal.insideSource { inside = true } catch {}
        check("inside a source, not 'start a new library here'", inside)
    }

    // one folder, two photographs each with an extra copy: one group's button
    // moves only its own extra, and putting back returns only that one
    do {
        guard let (dir, src, _, c) = fresh("group-trash") else { check("opens", false); return }
        defer { try? fm.removeItem(at: dir) }
        writeJPEG(src.appendingPathComponent("a.jpg"), seed: 471, side: 240, exifDate: "2022:03:01 09:00:00")
        writeJPEG(src.appendingPathComponent("b.jpg"), seed: 472, side: 240, exifDate: "2022:03:02 09:00:00")
        try? fm.copyItem(at: src.appendingPathComponent("a.jpg"), to: src.appendingPathComponent("a copy.jpg"))
        try? fm.copyItem(at: src.appendingPathComponent("b.jpg"), to: src.appendingPathComponent("b copy.jpg"))
        analyse(c)
        let bin = dir.appendingPathComponent("bin")
        try? fm.createDirectory(at: bin, withIntermediateDirectories: true)
        let toBin: (URL) throws -> URL = { u in
            let d = bin.appendingPathComponent(UUID().uuidString + "-" + u.lastPathComponent); try fm.moveItem(at: u, to: d); return d
        }
        eq("a single folder's duplicates are found", Tidy.plan(c).candidates.count, 2)
        let aGroup = c.scalarInt("SELECT cluster_id FROM member m JOIN file f ON f.id = m.file_id WHERE f.path LIKE '%/a.jpg';")
        let aExtras = Set(Tidy.plan(c).candidates.map(\.fileID).filter {
            c.scalarInt("SELECT cluster_id FROM member WHERE file_id = \($0);") == aGroup })
        let first = Tidy.run(c, only: aExtras, trash: toBin, trashFolder: { _ in bin })
        let second = Tidy.run(c, trash: toBin, trashFolder: { _ in bin })
        eq("one group's button moves its one extra", first.moved, 1)
        eq("the other goes with the button for all", second.moved, 1)
        eq("one copy of each photograph stays", files(src).count, 2)
        check("one of them a's", files(src).contains { $0.hasPrefix("a") } && files(src).contains { $0.hasPrefix("b") })
        let back = Tidy.restore(c, only: Set(second.movedIDs), trashFolder: { _ in bin })
        eq("undoing the last puts back only what it moved", back.restored, 1)
        eq("so b's extra is back and a's is still in the Trash", files(src).filter { $0.hasPrefix("b") }.count + files(src).filter { $0.hasPrefix("a") }.count * 10, 12)
    }

    // 10. a value holding "{0}" is shown as it is
    eq("filled in one pass", Lang.fill("{0} and {1}", ["trip {1}.jpg", "b"]), "trip {1}.jpg and b")
    let name = "trip {0}.jpg"
    eq("in English too", L("\(name): could not be moved: \("busy")"), "trip {0}.jpg: could not be moved: busy")
}

func testAreas() {
    print("\nworked-out places, by area")
    func row(_ id: Int, _ la: Double, _ lo: Double, _ t: String = "2019:07:14 12:00:00") -> Manual.Row {
        Manual.Row(id: id, path: "", localTime: t, timeSource: "exif", placeSource: "same day, same place", lat: la, lon: lo)
    }
    let rows = [row(1, 40.71, -74.00), row(2, 40.75, -73.98), row(3, 38.72, -9.15), row(4, 40.80, -73.95), row(5, 38.80, -9.20),
                row(6, 35.68, 139.69), Manual.Row(id: 7, path: "", localTime: nil, timeSource: "none", placeSource: "none")]
    let g = Manual.areas(rows)
    eq("three areas, largest first", g.map(\.count), [3, 2, 1])
    eq("New York's photographs together", Set(g[0].map(\.id)), [1, 2, 4])
    eq("a photograph without a place joins no area", g.flatMap { $0 }.count, 6)
    check("a worked-out place is one to look at", row(1, 0, 0).workedOut)
    check("an accepted one is not", !Manual.Row(id: 8, path: "", localTime: nil, timeSource: "exif", placeSource: "you confirmed it").workedOut)
    check("and reads as chosen, not inferred", !isInferred("you confirmed it"))
}

/// The Chinese option: English is untouched, Chinese fills values where the
/// translation places them, and stored English values are shown translated.
func testLang() {
    print("lang")
    let n = 3, name = "IMG_1.jpg"
    Lang.chinese = false
    eq("English is the sentence as written", L("Moved \(n) photo\(n == 1 ? "" : "s") into \(name)"),
       "Moved 3 photos into IMG_1.jpg")
    eq("English key replaces each value by its place", LString("Moved \(n) photo\(n == 1 ? "" : "s")").key, "Moved {0} photo{1}")
    eq("English stored value shown as stored", Ldyn("kept: you chose this copy"), "kept: you chose this copy")

    let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        .deletingLastPathComponent().appendingPathComponent("Resources/zh-Hans.json")
    let t = Lang.load(url)
    check("the Chinese table loads", t.strings.count > 600, "\(t.strings.count)")
    let saved = (Lang.table, Lang.dynamic)
    Lang.table = t.strings; Lang.dynamic = Lang.compile(t.dynamic)
    Lang.chinese = true
    defer { Lang.chinese = false; Lang.table = saved.0; Lang.dynamic = saved.1 }

    let moved = L("Moved \(n) photo\(n == 1 ? "" : "s") into \(name)")
    check("Chinese keeps the count and the name", moved.contains("3") && moved.contains("IMG_1.jpg") && !moved.contains("Moved"), moved)
    check("Chinese leaves out the English plural", !moved.contains("photos"), moved)
    eq("a sentence with no translation stays English", L("No such sentence \(n)"), "No such sentence 3")
    eq("a stored reason is translated", Ldyn("kept: you chose this copy"), "保留：你选择了这个副本")
    eq("a stored reason with values is translated", Ldyn("kept: 4032×3024, 2210 KB — most pixels in this group"),
       "保留：4032×3024，2210 KB——这一组中像素最多")
    eq("a stored place source with a number", Ldyn("nearest fix, 12 min"), "最近的定位，相隔 12 分钟")
    eq("an unknown stored value is shown as it is", Ldyn("something new"), "something new")
    eq("dates read the Chinese way", pretty("2023:07:03 17:19:00"), "2023年7月3日 17:19")
    eq("the day alone", prettyDay("2023:07:03 17:19:00"), "2023年7月3日")
    // switching takes effect at once, with no restart
    do {
        let ud = UserDefaults.standard, before = ud.string(forKey: Lang.defaultsKey)
        defer { if let b = before { ud.set(b, forKey: Lang.defaultsKey) } else { ud.removeObject(forKey: Lang.defaultsKey) }; Lang.chinese = true }
        check("switching to English changes the screen", Lang.set(.en))
        eq("and the next sentence is English", L("Moved \(n) photo\(n == 1 ? "" : "s") into \(name)"), "Moved 3 photos into IMG_1.jpg")
        eq("dates too", pretty("2023:07:03 17:19:00").contains("年"), false)
        check("choosing it again changes nothing", !Lang.set(.en))
        check("switching back to Chinese changes the screen", Lang.set(.zhHans))
        check("and the next sentence is Chinese", !L("Moved \(n) photo\(n == 1 ? "" : "s") into \(name)").contains("Moved"))
        eq("the choice is remembered", Lang.choice, .zhHans)
    }
    // every placeholder a translation uses is one the English sentence has
    var bad: [String] = []
    for (k, v) in t.strings {
        func marks(_ x: String) -> [String] {
            let re = try! NSRegularExpression(pattern: #"\{\d+\}"#)
            return re.matches(in: x, range: NSRange(x.startIndex..., in: x)).map { (x as NSString).substring(with: $0.range) }
        }
        let want = Set(marks(k)), got = marks(v)
        if !Set(got).isSubset(of: want) || Set(got).count != got.count { bad.append(k) }
    }
    check("translations use only their sentence's placeholders, once", bad.isEmpty, bad.prefix(3).joined(separator: " | "))
}

func testGazetteer() {
    print("\nplace names, offline")
    check("the places file is found and loaded", Gazetteer.places.count > 30_000)
    eq("Lisbon reads as Lisbon", Gazetteer.describe(38.7251, -9.1498), "Lisbon, Portugal")
    eq("Singapore by its coordinates", Gazetteer.describe(1.29, 103.85), "Singapore")
    eq("a little way out says near", Gazetteer.describe(65.68, -17.30), "near Akureyri, Iceland")
    eq("deep wilderness keeps its coordinates rather than a far town's name", Gazetteer.describe(44.6, -110.5), nil)
    eq("mid-ocean has no name", Gazetteer.describe(0.0, -140.0), nil)
    eq("a name finds the city", Gazetteer.search("Lisbon").first?.country, "Portugal")
    eq("so does a Japanese one", Gazetteer.search("東京").first?.name, "Tokyo")
    eq("and one typed without accents", Gazetteer.search("sao paulo").first?.name, "São Paulo")
    eq("the most populous comes first", Gazetteer.search("Springfield").first?.region, "Missouri")
    eq("one letter is not a search", Gazetteer.search("B").count, 0)
    // crossing the antimeridian: Fiji straddles ±180°
    check("the date line is not a wall", Gazetteer.nearest(-18.0, 179.99) != nil)
}

func testGuide() {
    print("\nthe guided review")
    eq("a clean collection needs nothing", Guide.cards(.init()).count, 0)
    var i = Guide.Inputs(); i.duplicates = 6; i.wastedBytes = 20_000_000; i.wrongZones = 104; i.wrongZoneDays = 51
    i.missingEither = 955; i.missingPlace = 955; i.editedCopies = 1
    let cs = Guide.cards(i)
    eq("wrong times come first — they are wrong data", cs.first?.kind, .wrongTime)
    eq("in plain words", cs.first?.title, "104 photos show the wrong time")
    check("and say how many land on the wrong day", cs.first?.detail.contains("51 of them") == true)
    eq("singular where it is one", cs.first { $0.kind == .edited }?.title, "1 edited copy")
    eq("order", cs.map(\.kind), [.wrongTime, .duplicates, .edited, .missing])
    var j = i; j.duplicates = 7
    check("a new duplicate changes the card's signature",
          Guide.cards(j).first { $0.kind == .duplicates }?.signature != cs.first { $0.kind == .duplicates }?.signature)
}

func testExport() {
    print("\nexport")
    eq("a plain value is left alone", Export.field("IMG_1.JPG"), "IMG_1.JPG")
    eq("a comma is quoted", Export.field("a,b.jpg"), "\"a,b.jpg\"")
    eq("a quote is doubled", Export.field("say \"cheese\".jpg"), "\"say \"\"cheese\"\".jpg\"")
    eq("a newline is quoted", Export.field("a\nb"), "\"a\nb\"")
    eq("a formula in a path is defused", Export.field("=HYPERLINK(1)", defuse: true), "\"'=HYPERLINK(1)\"")
    // found on real data: the guard once turned every western offset into '-07:00
    let west = Export.Record(asset: 1, kept: "/a.jpg", duplicates: [], recoverableBytes: 0,
                             localTime: nil, utcOffset: "-07:00", instantUTC: nil,
                             timeSource: "exif", zoneSource: "tag", latitude: 37.7,
                             longitude: -122.4, placeSource: "measured")
    let row = Export.csv([west]).components(separatedBy: "\r\n")[1]
    check("a negative offset survives export", row.contains(",-07:00,"))
    check("a western longitude survives export", row.contains(",-122.400000,"))
    eq("exif time becomes ISO", Export.isoLocal("2021:03:07 14:22:31"), "2021-03-07T14:22:31")

    let rec = Export.Record(asset: 7, kept: "/p/a,1.jpg", duplicates: ["/p/b.jpg", "/p/c.jpg"],
                            recoverableBytes: 10, localTime: "2021-03-07T14:22:31",
                            utcOffset: nil, instantUTC: nil, timeSource: "exif",
                            zoneSource: "none", latitude: nil, longitude: nil, placeSource: "none")
    let lines = Export.csv([rec]).components(separatedBy: "\r\n")
    eq("header row first", lines.first?.hasPrefix("asset,kept,duplicates"), true)
    check("duplicates share one quoted cell", lines[1].contains("\"/p/b.jpg\n/p/c.jpg\""))
    check("no zone means no instant, not a UTC guess", lines[1].contains(",,,exif,none"))
    if let d = try? Export.json([rec]),
       let back = try? JSONDecoder().decode([Export.Record].self, from: d) {
        eq("json round-trips", back, [rec])
    } else { check("json encodes", false) }
}

func testDecisions() {
    print("\nexplaining a decision")
    func asset(_ files: [Decisions.FileClaim], _ r: Resolver.Resolved, method: String = "single") -> Decisions.Asset {
        .init(clusterID: 1, method: method, files: files, resolution: r)
    }
    func file(_ id: Int, _ t: String?, lat: Double? = nil) -> Decisions.FileClaim {
        .init(id: id, path: "/p/IMG_\(id).JPG", role: id == 1 ? "canonical" : "duplicate",
              reason: id == 1 ? "kept: 4032×3024, 3000 KB" : "duplicate", capturedAt: t,
              utcOffset: nil, lat: lat, lon: lat, model: nil, bytes: 1, width: 1, height: 1)
    }
    var r = Resolver.Resolved(clusterID: 1, localTime: "2019:07:04 18:30:00", timeSource: "exif")

    // copies that disagree about the date: say so, and say which won and why
    let t = Decisions.time(asset([file(1, "2019:07:04 18:30:00"), file(2, "2020:01:02 09:00:00")], r, method: "similar"))
    check("disagreeing copies are named", t.why.contains("disagree") && t.why.contains("2 Jan 2020"))
    check("and the rule is stated", t.why.contains("earliest"))

    r.timeSource = "mtime (unreliable)"
    let m = Decisions.time(asset([file(1, nil)], r))
    eq("a file date is inferred", m.provenance, .inferred)
    check("and it warns what a file date usually is", m.why.contains("copied or exported"))

    r.zoneSource = "nearest dated photo"; r.utcOffset = "+02:00"
    let z = Decisions.zone(asset([file(1, nil)], r))
    eq("a borrowed zone is inferred", z.provenance, .inferred)
    check("and names the two-day window", z.why.contains("two days"))
    r.zoneSource = "you chose it"
    eq("a chosen zone is credited to the person", Decisions.zone(asset([file(1, nil)], r)).provenance, .chosen)

    r.lat = 1; r.lon = 2; r.placeSource = "nearest fix, 12 min"
    var params = Resolver.Params(); params.travelMinutes = 45
    let p = Decisions.place(asset([file(1, nil)], r), params)
    check("a borrowed place gives the gap and the bound it used",
          p.why.contains("12 min") && p.why.contains("45-minute"))
    r.placeSource = "same day, same place"; params.dayRadiusKM = 10
    check("a same-day place gives the radius it used",
          Decisions.place(asset([file(1, nil)], r), params).why.contains("10 km"))
}

func testCatalog() {
    print("\ncatalog")
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory())
        .appendingPathComponent("pm-test-\(UUID().uuidString)/catalog.sqlite")
    guard let c = try? Catalog(url: tmp) else { check("opens", false); return }
    check("opens and migrates", true)
    try? c.transaction {
        let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,?);")
        st.bind(1, "/tmp/x").bind(2, 1.0).done(); st.finalize()
    }
    eq("insert + read back", c.scalarInt("SELECT COUNT(*) FROM source;"), 1)
    eq("last rowid", c.lastInsertRowID > 0, true)
    // rollback on error must leave nothing behind
    try? c.transaction {
        let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,?);")
        st.bind(1, "/tmp/y").bind(2, 1.0).done(); st.finalize()
        throw Catalog.Err.sql("deliberate")
    }
    eq("transaction rolls back on throw", c.scalarInt("SELECT COUNT(*) FROM source;"), 1)
    try? FileManager.default.removeItem(at: tmp.deletingLastPathComponent())
}

// ---------------------------------------------------------------- main

let args = CommandLine.arguments
// Unbuffered, so a hang shows where it is: block-buffered output to a file stops at
// an arbitrary flush boundary, not at the test that is stuck.
setvbuf(stdout, nil, _IONBF, 0)

// `analyse <folder> [radius]` runs the real pipeline into the app's catalog.
// `sweep <folder> [limit]`    reports the radius dial's effect on this collection.
if args.count > 2, args[1] == "analyse" {
    let r = args.count > 3 ? Int(args[3]) ?? 4 : 4
    print("analysing \(args[2]) at radius \(r)")
    try Integration.run(folder: URL(fileURLWithPath: args[2]), radius: r,
                        catalogURL: Integration.appCatalogURL(), limit: nil)
    print("\nwritten to \(Integration.appCatalogURL().path)")
    exit(0)
}
// `resume` runs the app's own stages on the app's catalog — scan, read what is
// unread, group, resolve — without wiping anything, exactly as ⌘R does.
if args.count > 1, args[1] == "resume" {
    let c = try Catalog(url: Integration.appCatalogURL())
    let t0 = Date()
    let sr = Ingest.scan(c)
    let er = Ingest.extract(c, workers: Ingest.workers)
    let rep = try Pipeline.cluster(c, radius: Pipeline.radius(c))
    let res = try Pipeline.resolve(c)
    let s = res.stats, n = max(1, res.resolved.count)
    print("scan: \(sr.seen) seen, \(sr.added) new, \(sr.changed) changed, \(sr.removed) gone")
    print(String(format: "read: %d (%d could not be opened) in %.0fs", er.done, er.failed, Date().timeIntervalSince(t0)))
    print("groups: \(rep.assets) assets, \(rep.duplicates) duplicates")
    print("time: exif \(s.timeFromExif) · filename \(s.timeFromName) · instant \(s.timeFromInstant) · mtime \(s.timeFromMtime)")
    print("zone: tag \(s.zoneFromTag) · derived \(s.zoneDerived) · place \(s.zoneFromPlace) · neighbour \(s.zoneFromNeighbour) · yours \(s.zoneFromYou)  → \(s.zoned * 100 / n)% zoned")
    exit(0)
}
// `cells <a> <b> [<a> <b> …]` — what the matcher measures between two stills (a diagnostic)
if args.count > 3, args[1] == "cells" {
    var i = 2
    while i + 1 < args.count {
        let fa = Extractor.extract(URL(fileURLWithPath: args[i]), isImage: true)
        let fb = Extractor.extract(URL(fileURLWithPath: args[i + 1]), isImage: true)
        if let ta = fa?.thumb.map({ [UInt8]($0) }), let tb = fb?.thumb.map({ [UInt8]($0) }) {
            let m = Clusterer.measure(ta, tb)
            let d = ((fa?.dhash64 ?? 0) ^ (fb?.dhash64 ?? 0)).nonzeroBitCount
            print(String(format: "dhash %2d  hi %5.2f  lo %5.2f  worst %6.2f  %@  %@  |  %@", d, m.hi, m.lo, Clusterer.worstCell(ta, tb),
                         "\(Clusterer.verify(ta, tb))", fa?.pixelHash == fb?.pixelHash ? "same-pixels" : "-",
                         (args[i + 1] as NSString).lastPathComponent))
        } else { print("unreadable: \(args[i]) \(args[i + 1])") }
        i += 2
    }
    exit(0)
}
// `vdet <file>` — is video fingerprinting deterministic? (a diagnostic)
if args.count > 2, args[1] == "vdet" {
    let u = URL(fileURLWithPath: args[2])
    for _ in 0..<3 {
        if let v = VideoExtractor.extract(u) { print(v.duration, v.frames.map { String($0, radix: 16) }) }
    }
    exit(0)
}
// `audit` — zone contradictions in the app's catalog
if args.count > 1, args[1] == "audit" {
    let c = try Catalog(url: Integration.appCatalogURL())
    let res = Resolver.resolve(Pipeline.claims(c), picks: Pipeline.picks(c), params: Pipeline.params(c)).out
    let f = Audit.zones(res)
    print("\(f.count) contradictions")
    // `audit dump` lists every flagged asset, for comparing two runs
    if args.count > 2, args[2] == "dump" { for x in f.sorted(by: { $0.clusterID < $1.clusterID }) { print("\(x.clusterID) \(x.offset) \(x.expected) \(x.kind.rawValue)") }; exit(0) }
    let src = Dictionary(grouping: f, by: { x in res.first { $0.clusterID == x.clusterID }?.zoneSource ?? "?" }).mapValues(\.count)
    print("blamed zone came from:", src.sorted { $0.value > $1.value }.map { "\($0.key) ×\($0.value)" }.joined(separator: ", "))
    for x in f.prefix(12) { print("  [\(x.kind.rawValue)] asset \(x.clusterID) vs \(x.other ?? 0): \(x.offset) vs \(x.expected) — \(x.note)") }
    let kinds = Dictionary(grouping: f, by: { "\($0.offset) vs \($0.expected)" }).mapValues(\.count)
    var years: [String: Int] = [:], models: [String: Int] = [:], dayChanges = 0
    for x in f {
        guard let r = res.first(where: { $0.clusterID == x.clusterID }), let t = r.localTime, let i = r.instant else { continue }
        years[String(t.prefix(4)), default: 0] += 1
        let fixed = Resolver.wallClock(i, offset: Resolver.offsetSeconds(x.expected))
        if fixed.prefix(10) != t.prefix(10) { dayChanges += 1 }
    }
    if let st = try? c.prepare("SELECT COALESCE(f.model,'(no camera)') FROM member m JOIN file f ON f.id=m.file_id WHERE m.role='canonical' AND m.cluster_id IN (\(f.map { String($0.clusterID) }.joined(separator: ",")));") {
        while st.step() { models[st.text(0) ?? "", default: 0] += 1 }
        st.finalize()
    }
    print("years:", years.sorted { $0.key < $1.key }.map { "\($0.key) ×\($0.value)" }.joined(separator: ", "))
    print("cameras:", models.sorted { $0.value > $1.value }.prefix(5).map { "\($0.key) ×\($0.value)" }.joined(separator: ", "))
    print("corrected, \(dayChanges) of \(f.count) would move to a different calendar day")
    print("by pattern:", kinds.sorted { $0.value > $1.value }.prefix(6).map { "\($0.key) ×\($0.value)" }.joined(separator: ", "))
    exit(0)
}
// Crash tests (Tests/crash_test.sh), one step each on an existing catalog so a run
// can be killed and the next resumed:
//   prep <folder> <catalog>      read, group and resolve into a new catalog
//   actc <catalog> <out>         write the clean library (resumes)
//   undoc <catalog> <out>        remove what was written
//   tidyc <catalog> <trash-dir>  move duplicates into <trash-dir> (a stand-in Trash)
//   restorec <catalog> <trash-dir>  put them back
if args.count > 3, args[1] == "prep" {
    let catURL = URL(fileURLWithPath: args[3]); try? FileManager.default.removeItem(at: catURL)
    let c = try Catalog(url: catURL)
    try c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                        st.bind(1, args[2]).done(); st.finalize() }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: Ingest.workers)
    let rep = try Pipeline.cluster(c, radius: 4); _ = try Pipeline.resolve(c)
    print("\(rep.assets) assets, \(rep.livePhotos) live, \(rep.duplicates) duplicates"); exit(0)
}
if args.count > 3, args[1] == "actc" {
    let r = try Act.run(try Catalog(url: URL(fileURLWithPath: args[2])), root: args[3], workers: Ingest.workers)
    print("planned \(r.planned), written \(r.written), already \(r.alreadyDone), failed \(r.failed)")
    for (f, why) in r.failures { print("  FAILED \((f as NSString).lastPathComponent): \(why)") }
    exit(0)
}
// `movec <catalog> <out>` — the same, building the library out of the originals and
// removing each once its copy is verified. Only ever run on a drawn library.
if args.count > 3, args[1] == "movec" {
    let r = try Act.run(try Catalog(url: URL(fileURLWithPath: args[2])), root: args[3],
                        mode: Act.Mode(move: true, removal: .delete, lookAlikes: true), workers: Ingest.workers)
    print("extras \(r.extras.moved), written \(r.written), renamed \(r.moved), released \(r.released), already \(r.alreadyDone), failed \(r.failed), not released \(r.notReleased)")
    for (f, why) in r.failures { print("  FAILED \((f as NSString).lastPathComponent): \(why)") }
    for w in r.extras.reasons { print("  extra: " + w) }
    exit(0)
}
if args.count > 3, args[1] == "undoc" {
    let r = Act.undo(try Catalog(url: URL(fileURLWithPath: args[2])), root: args[3])
    print("removed \(r.removed), changed \(r.keptChanged), missing \(r.missing)"); exit(0)
}
if args.count > 3, args[1] == "tidyc" {
    let dir = URL(fileURLWithPath: args[3])
    let r = Tidy.run(try Catalog(url: URL(fileURLWithPath: args[2])), trash: { u in
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        var d = dir.appendingPathComponent(u.lastPathComponent), k = 2
        while FileManager.default.fileExists(atPath: d.path) {
            d = dir.appendingPathComponent(u.deletingPathExtension().lastPathComponent + " \(k)." + u.pathExtension); k += 1
        }
        try FileManager.default.moveItem(at: u, to: d); return d
    }, trashFolder: { _ in dir })
    print("moved \(r.moved), skipped \(r.skipped)"); for w in r.reasons { print("  " + w) }; exit(0)
}
if args.count > 3, args[1] == "restorec" {
    let dir = URL(fileURLWithPath: args[3])
    let r = Tidy.restore(try Catalog(url: URL(fileURLWithPath: args[2])), trashFolder: { _ in dir })
    print("restored \(r.restored), missing \(r.missing), occupied \(r.occupied)"); exit(0)
}

// `known <folder> <catalog> <out>` — the whole pipeline on a folder into a given
// catalog, then a clean library into <out>; audit findings to <catalog>.audit.json.
// Scored by Tests/check_known.py against the answers Tests/known_library.py wrote.
if args.count > 4, args[1] == "known" {
    let catURL = URL(fileURLWithPath: args[3])
    try? FileManager.default.removeItem(at: catURL)
    let c = try Catalog(url: catURL)
    try c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                        st.bind(1, args[2]).done(); st.finalize() }
    let sr = Ingest.scan(c); let er = Ingest.extract(c, workers: Ingest.workers)
    let rep = try Pipeline.cluster(c, radius: 4)
    let res = try Pipeline.resolve(c)
    let findings = Audit.zones(res.resolved).map { ["cluster": $0.clusterID, "offset": $0.offset,
                                                     "expected": $0.expected, "kind": $0.kind.rawValue] as [String: Any] }
    try JSONSerialization.data(withJSONObject: findings).write(to: URL(fileURLWithPath: args[3] + ".audit.json"))
    // a fifth argument `move` builds the library out of the originals instead — only
    // ever on a copy of the drawn library
    let mode = args.count > 5 && args[5] == "move" ? Act.Mode(move: true, removal: .delete, lookAlikes: true) : .copy
    let act = try Act.run(c, root: args[4], mode: mode, workers: Ingest.workers)
    print("scanned \(sr.seen), read \(er.done) (\(er.failed) failed) → \(rep.assets) assets, \(rep.livePhotos) live, \(rep.duplicates) duplicates")
    print("wrote \(act.written), failed \(act.failed)" + (mode.move ? ", renamed \(act.moved), extras removed \(act.extras.moved), originals removed \(act.released), not removed \(act.notReleased)" : ""))
    for w in act.extras.reasons { print("  extra left: " + w) }
    for (f, why) in act.failures { print("  FAILED \((f as NSString).lastPathComponent): \(why)") }
    exit(0)
}
// `plan` — what a merged copy of the app's catalog would contain. Writes nothing.
if args.count > 1, args[1] == "plan" {
    let c = try Catalog(url: Integration.appCatalogURL())
    let s = Act.summary(c, options: .init())
    print("\(s.photographs) photographs + \(s.clips) live clips = \(s.files) files, \(byteString(s.bytes))")
    print("dates filled \(s.datesFilled) · places from sidecars \(s.placesRead) · places worked out \(s.placesWorkedOut) · zones worked out \(s.zonesWorkedOut)")
    print("undated \(s.undated) · named in UTC \(s.inUTC)")
    let items = Act.plan(c)
    // a suffix *after* the HHMMSS field — the time itself also ends in _digits
    let collisions = items.filter { $0.target.range(of: #"_\d{6}Z?_\d+\.[a-z0-9]+$"#, options: .regularExpression) != nil }.count
    print("same-second collisions given _N: \(collisions); distinct targets: \(Set(items.map { $0.target.lowercased() }).count) of \(items.count)")
    s.sample.forEach { print("  " + $0) }
    let sp = Act.space(c, root: NSTemporaryDirectory() + "photomerge-plan-probe")
    print("space: need \(byteString(sp.need)), free \(byteString(sp.free)) → \(sp.need <= sp.free ? "fits" : "refused")")
    exit(0)
}
// `act <folder> <out>` runs the whole thing on a folder into a fresh catalog, then
// writes the merged copy to <out>: the end-to-end check on real files.
if args.count > 3, args[1] == "act" {
    let tmp = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("pm-act-\(UUID().uuidString)/c.sqlite")
    let c = try Catalog(url: tmp)
    try c.transaction { let st = try c.prepare("INSERT INTO source(path, added_at) VALUES(?,0);")
                        st.bind(1, args[2]).done(); st.finalize() }
    _ = Ingest.scan(c); _ = Ingest.extract(c, workers: Ingest.workers)
    let rep = try Pipeline.cluster(c, radius: 4); _ = try Pipeline.resolve(c)
    print("\(rep.assets) photographs (\(rep.livePhotos) Live Photos, \(rep.duplicates) duplicates)")
    let t0 = Date()
    let r = try Act.run(c, root: args[3], workers: Ingest.workers)
    print(String(format: "written %d, failed %d in %.1fs", r.written, r.failed, Date().timeIntervalSince(t0)))
    for (f, why) in r.failures.prefix(10) { print("  FAILED \((f as NSString).lastPathComponent): \(why)") }
    exit(0)
}
// `regroup [radius]` re-runs grouping and resolution on the app's catalog, no rescan.
if args.count > 1, args[1] == "regroup" {
    let c = try Catalog(url: Integration.appCatalogURL())
    let r = args.count > 2 ? Int(args[2]) ?? Pipeline.radius(c) : Pipeline.radius(c)
    let rep = try Pipeline.cluster(c, radius: r)
    try Pipeline.resolve(c)
    print("radius \(r): \(rep.assets) assets, \(rep.duplicates) duplicates, longest chain \(rep.longestChain)")
    if let st = try? c.prepare("SELECT outcome, COUNT(*) FROM pair GROUP BY 1 ORDER BY 2 DESC;") {
        while st.step() { print("  \(st.text(0) ?? "")  \(st.int(1))") }
        st.finalize()
    }
    exit(0)
}
// `preview` times the dial previews on the app's catalog — they must feel live.
if args.count > 1, args[1] == "preview" {
    let c = try Catalog(url: Integration.appCatalogURL())
    var t = Date()
    let items = Pipeline.imageItems(c)
    print(String(format: "load %d items          %.2fs", items.count, Date().timeIntervalSince(t)))
    t = Date()
    let pv = Preview.radii(items, [0, 2, 4, 6, 8])
    print(String(format: "5 radii                  %.2fs", Date().timeIntervalSince(t)))
    for r in pv.rows {
        print("  r\(r.radius): dupes \(r.duplicates) merged \(r.merged) review \(r.variants) rejected \(r.rejected) bursts \(r.bursts) chain \(r.longestChain)")
    }
    t = Date()
    let inputs = Pipeline.claims(c)
    let now = Resolver.resolve(inputs, picks: Pipeline.picks(c)).out
    print(String(format: "load + resolve           %.2fs", Date().timeIntervalSince(t)))
    for (d, m) in [(25.0, 60.0), (10, 30), (50, 120), (100, 240)] {
        t = Date()
        var p = Resolver.Params(); p.dayRadiusKM = d; p.travelMinutes = m
        let pr = Preview.places(inputs, picks: Pipeline.picks(c), current: now, candidate: p)
        let g = pr.changes.filter { $0.kind == .gained }.count, l = pr.changes.filter { $0.kind == .lost }.count
        print(String(format: "  %3.0f km / %3.0f min: located %d (+%d −%d, %d moved)   %.2fs",
                     d, m, pr.located, g, l, pr.changes.count - g - l, Date().timeIntervalSince(t)))
    }
    exit(0)
}
// `backtest [catalog]` hides the zone on days that have one and re-derives it.
if args.count > 1, args[1] == "backtest" {
    let url = args.count > 2 ? URL(fileURLWithPath: args[2]) : Integration.appCatalogURL()
    print("back-testing the ballot against \(url.path)")
    if args.count > 3, args[3] == "sweep" { try Backtest.sweepDaylight(url) }
    else { Backtest.report(try Backtest.run(url)) }
    exit(0)
}
if args.count > 2, args[1] == "sweep" {
    let lim = args.count > 3 ? Int(args[3]) : nil
    try Integration.radiusSweep(folder: URL(fileURLWithPath: args[2]), limit: lim)
    exit(0)
}

let root = args.count > 1 ? URL(fileURLWithPath: args[1]) : nil

print("PhotoMerge engine tests")
testBKTree()
testCascade()
testRealFindings()
testVideo()
testResolver()
testBallot()
testCatalog()
testPipeline()
testDecisions()
testExport()
testPreview()
testPreviewOrder()
testIngest()
testNamesAndSidecars()
testInstants()
testTakeoutEndToEnd()
testCompanions()
testExifTool()
testAct()
testPlanList()
testSaveAgain()
testLocalDifference()
testAudit()
testManual()
testGuide()
testSnapshot()
testTidy()
testKeeper()
testVideoDates()
testMove()
testSaveRules()
testReview3()
testAreas()
testActRules()
testGazetteer()
testLang()
testReview4()
if let root {
    testSniff(root)
    testExtract(root)
} else {
    print("\n(pass a folder to also run the real-file tests)")
}

print("\n\(checks - failures)/\(checks) passed")
exit(failures == 0 ? 0 : 1)
