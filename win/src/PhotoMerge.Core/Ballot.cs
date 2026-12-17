using System.Text;

namespace PhotoMerge;

/// When a whole day has no timezone — no offset tag, no measured fix, no located
/// neighbour in range — score every real offset by independent local signals and
/// present a ranked ballot (PLAN §7.4).
///
/// v1 **proposes only**. Nothing is written, and a ballot that cannot separate its
/// top two candidates says so rather than picking one (INHERITED §2.20).
public static class Ballot
{
    /// Offsets that real places actually use, including the quarter- and half-hour
    /// ones. Scoring all 24 integers would invent candidates nobody lives in.
    public static readonly List<double> Candidates = new double[]
    {
        -12, -11, -10, -9.5, -9, -8, -7, -6, -5, -4, -3.5, -3, -2, -1,
        0, 1, 2, 3, 3.5, 4, 4.5, 5, 5.5, 5.75, 6, 6.5, 7, 8, 8.75,
        9, 9.5, 10, 10.5, 11, 12, 12.75, 13, 14,
    }.Select(x => x * 3600).ToList();

    // MARK: inputs

    public sealed record Photo
    {
        public int SecondsOfDay { get; set; }       // wall clock, as recorded
        public double? Ev { get; set; }             // exposure value, the light meter
        public double? EpochMillisName { get; set; }  // an absolute timestamp from the filename
    }

    public sealed record Context
    {
        public int Day { get; set; }                          // days since epoch
        public List<Photo> Photos { get; set; } = new();
        /// Longitude of the day's place, if anything is known. An *inferred* place is
        /// allowed here because a ballot only proposes; it may never certify (§2.16).
        public double? Longitude { get; set; }
        public bool LongitudeIsMeasured { get; set; } = false;
        /// Offset of the nearest day that does have one, and how many days away.
        public double? NeighbourOffset { get; set; }
        public int NeighbourGapDays { get; set; } = 999;
        /// What this camera body used most within a few days either side.
        public double? DeviceOffset { get; set; }
        public int DeviceSamples { get; set; } = 0;
    }

    // MARK: signals

    public sealed record Signal
    {
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        /// 0…1. Higher is better. A signal that cannot speak returns nil instead of 0.5.
        public Func<double, double?> Score { get; init; } = _ => null;
    }

    /// The daylight signal's shape. `daylightPlateau` hours either side of the
    /// implied offset score full marks; beyond `daylightCutoff` it scores nothing.
    /// A plateau rather than a peak because the centre of a day's *photography* is
    /// not the centre of its *daylight* — people shoot in the afternoon — so this
    /// signal can rule a candidate out but must not be trusted to rank.
    /// Set to 0/0 to switch the signal off.
    ///
    /// 4 and 12 are measurements, not preferences: on a 1,354-day back-test a
    /// narrower shape ranked worse than having no daylight signal at all, while
    /// this one keeps the truth among the three offered 95% of the time and halves
    /// how often the ballot is confidently wrong. See `./test.sh backtest … sweep`.
    public static double DaylightPlateau = 4.0;
    public static double DaylightCutoff = 12.0;

    /// Waking hours. Outside this, a day of photographs is implausible.
    public static double WakingStart = 7.0;
    public static double WakingEnd = 24.0;

    /// Swift's `max(a, b)`, which differs from Math.Max when one side is not a number.
    private static double Max(double a, double b) => b >= a ? b : a;

    public static List<Signal> Signals(Context ctx)
    {
        var @out = new List<Signal>();

        // 1. neighbour continuity — strongest when the gap is short
        if (ctx.NeighbourOffset is { } n && ctx.NeighbourGapDays <= 14)
        {
            var gap = (double)ctx.NeighbourGapDays;
            @out.Add(new Signal
            {
                Name = L("Neighbouring day"),
                Detail = L($"the nearest day with a known zone is {ctx.NeighbourGapDays} day{(ctx.NeighbourGapDays == 1 ? "" : "s")} away, at {Resolver.OffsetString(n)}"),
                Score = cand =>
                {
                    // a day next door is almost certainly the same zone; a fortnight
                    // away could be a different continent
                    var hoursApart = Math.Abs(cand - n) / 3600;
                    var trust = Max(0.15, 1 - gap / 14);
                    return Max(0, 1 - hoursApart / 12) * trust + (1 - trust) * 0.5;
                },
            });
        }

        // 2. diurnal plausibility — do the resulting local times look like a day?
        var sods = ctx.Photos.Select(p => p.SecondsOfDay).ToList();
        if (sods.Count >= 3)
        {
            @out.Add(new Signal
            {
                Name = L("Time of day"),
                Detail = L($"{sods.Count} photographs; a day's photography falls in waking hours"),
                Score = _ =>
                    // The wall clock IS the local time. This signal therefore judges
                    // the *recorded* clock, not the candidate — it can only reject a
                    // day whose clock is implausible under any zone, so it abstains.
                    null,
            });
        }

        // 3. the daylight curve — the one signal that needs no other photo located
        if (ctx.Longitude is { } lon && DaylightCutoff > 0)
        {
            var bright = new List<(double, double)>();
            foreach (var p in ctx.Photos)
                if (p.Ev is { } ev) bright.Add(((double)p.SecondsOfDay / 3600, ev));
            if (bright.Count >= 4)
            {
                // EV-weighted centre of the day's light: the brighter the frame, the
                // nearer it sits to solar noon.
                var maxEV = bright[0].Item2;
                foreach (var b in bright) if (maxEV < b.Item2) maxEV = b.Item2;
                var weights = bright.Select(b => Max(0, b.Item2 - (maxEV - 6))).ToList();   // top ~6 stops
                var total = 0.0;
                foreach (var w in weights) total += w;
                if (total > 0)
                {
                    var sum = 0.0;
                    for (var k = 0; k < bright.Count; k++) sum += bright[k].Item1 * weights[k];
                    var centre = sum / total;
                    // Solar noon happens at UTC 12 − lon/15, so in a zone with offset o
                    // it falls at local 12 − lon/15 + o. The observed centre is local.
                    var implied = (centre - 12 + lon / 15) * 3600;
                    @out.Add(new Signal
                    {
                        Name = L("Daylight"),
                        Detail = Printf(L("the day's light peaks at %02d:%02d local, which puts solar noon at %@"),
                                        Fmt.F($"{(int)centre:00}"), Fmt.F($"{(int)((centre - Math.Floor(centre)) * 60):00}"),
                                        Resolver.OffsetString(implied)),
                        Score = cand =>
                        {
                            var hoursOff = Math.Abs(cand - implied) / 3600;
                            // A barely-sloped plateau, not a flat one: inside the
                            // window this must not out-rank real evidence, but it
                            // still has to order the ties it creates, and the sun's
                            // own position is the only meaningful direction to
                            // order them in.
                            if (hoursOff <= DaylightPlateau)
                            {
                                return 1 - 0.05 * (hoursOff / DaylightPlateau);
                            }
                            var span = DaylightCutoff - DaylightPlateau;
                            return Max(0, 1 - (hoursOff - DaylightPlateau) / span);
                        },
                    });
                }
            }
        }

        // 4. device habit — a phone usually carries a zone, so its own history is good
        if (ctx.DeviceOffset is { } d && ctx.DeviceSamples >= 3)
        {
            @out.Add(new Signal
            {
                Name = L("This camera"),
                Detail = L($"used {Resolver.OffsetString(d)} on {ctx.DeviceSamples} nearby days"),
                Score = cand => Math.Abs(cand - d) < 1 ? 1.0 : Max(0, 1 - Math.Abs(cand - d) / 3600 / 12),
            });
        }

        // 5. an absolute timestamp in the filename pins the offset outright
        var named = ctx.Photos.FirstOrDefault(p => p.EpochMillisName != null);
        if (named != null && named.EpochMillisName is { } ms)
        {
            var sod = named.SecondsOfDay;
            var utcSod = (ms / 1000) % 86400;
            var implied = (double)sod - utcSod;
            if (implied > 43200) implied -= 86400;
            if (implied < -43200) implied += 86400;
            @out.Add(new Signal
            {
                Name = L("Filename"),
                Detail = L($"an epoch-millisecond filename fixes the instant, implying {Resolver.OffsetString(implied)}"),
                Score = cand => Math.Abs(cand - implied) < 900 ? 1.0 : 0.0,
            });
        }

        return @out;
    }

    // MARK: the ballot

    public sealed record Candidate
    {
        public double Offset { get; init; }
        public double Score { get; init; }
        /// Per-signal scores, so the UI can show *why* rather than a blended number.
        public List<(string, double)> PerSignal { get; init; } = new();
        public string OffsetString => Resolver.OffsetString(Offset);
    }

    public sealed record Result
    {
        public List<Candidate> Ranked { get; set; } = new();
        public List<string> Signals { get; set; } = new();          // what spoke, in words
        /// True when the top two are too close to separate. A refusal, not a failure.
        public bool Indistinguishable { get; set; } = false;
        public double Margin { get; set; } = 0;
        public bool Usable => Ranked.Count > 0 && !Indistinguishable;
    }

    /// Below this, the top candidate is not offered at all.
    public static double ConfidenceFloor = 0.45;
    /// Two candidates within this of each other cannot be separated.
    public static double SeparationMargin = 0.08;

    public static Result Rank(Context ctx)
    {
        var r = new Result();
        var sigs = Signals(ctx).Where(s => Candidates.Any(c => s.Score(c) != null)).ToList();
        if (sigs.Count == 0) return r;
        r.Signals = sigs.Select(s => $"{s.Name} — {s.Detail}").ToList();

        var scored = new List<Candidate>();
        foreach (var cand in Candidates)
        {
            var per = new List<(string, double)>();
            double sum = 0.0, n = 0.0;
            foreach (var s in sigs)
            {
                if (s.Score(cand) is not { } v) continue;
                per.Add((s.Name, v));
                sum += v; n += 1;
            }
            if (!(n > 0)) continue;
            scored.Add(new Candidate { Offset = cand, Score = sum / n, PerSignal = per });
        }
        // Weights are deliberately equal: they ship unblended until back-testing on
        // days whose zone IS known says how to combine them (PLAN §15.4). A confident
        // single number from unvalidated weights is the failure mode to avoid.
        // Deterministic: Swift's sort is not stable, and two candidates scoring
        // the same must not swap places between runs of the same collection.
        scored.Sort((a, b) => a.Score != b.Score ? (a.Score > b.Score ? -1 : 1) : a.Offset.CompareTo(b.Offset));
        r.Ranked = scored.Take(3).ToList();

        if (r.Ranked.Count > 0)
        {
            var best = r.Ranked[0];
            if (best.Score < ConfidenceFloor) r.Indistinguishable = true;
            if (r.Ranked.Count > 1)
            {
                r.Margin = best.Score - r.Ranked[1].Score;
                if (r.Margin < SeparationMargin) r.Indistinguishable = true;
            }
        }
        return r;
    }

    /// An epoch-millisecond filename, as Android and WeChat exports produce:
    /// `mmexport1500000000000.jpg`, `1500000000000.jpg`.
    public static double? EpochMillisFromName(string name)
    {
        var digits = new StringBuilder();
        var count = 0;
        var ascii = true;
        foreach (var ch in name.EnumerateRunes())
        {
            if (Rune.IsNumber(ch))
            {
                digits.Append(ch.ToString()); count += 1;
                if (!(ch.Value >= '0' && ch.Value <= '9')) ascii = false;
            }
            else if (count > 0) break;
        }
        // 13 digits ≈ 2001…2286 in milliseconds
        if (count != 13 || !ascii || Fmt.ParseDouble(digits.ToString()) is not { } v) return null;
        var seconds = v / 1000;
        return seconds > 978_307_200 && seconds < 9_999_999_999 ? v : null;
    }

    /// Swift's `String(format:)` for the one sentence here that is written that way:
    /// its key keeps the printf holes ("%02d", "%@") the Mac's table is keyed by, and
    /// each is filled, in order, with a value already formatted.
    private static string Printf(string format, params string[] args)
    {
        var i = 0;
        return System.Text.RegularExpressions.Regex.Replace(format, "%(02d|@)", m => i < args.Length ? args[i++] : m.Value);
    }
}
