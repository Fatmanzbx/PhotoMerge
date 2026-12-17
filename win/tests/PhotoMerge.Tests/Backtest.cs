namespace PhotoMerge.Tests;

/// M6's exit criterion (PLAN §11): on days whose zone *is* known, hide it and
/// re-derive it from the ballot. The top pick must be right at least 90% of the
/// time, and it must never be *silently* wrong — a wrong answer the ballot offered
/// confidently is a much worse failure than one it refused to separate.
///
/// This reads a catalog the app has already filled. It writes nothing.
public static class Backtest
{
    public sealed class Score
    {
        public int Days = 0;                // days with a known zone and enough evidence
        public int Contradictory = 0;       // days whose own files disagree: not scorable
        public int Skipped = 0;             // no signal spoke: the ballot stayed silent
        public int Top = 0;                 // top candidate exactly right
        public int Offered = 0;             // right answer somewhere in the three offered
        public int ConfidentlyWrong = 0;    // top wrong AND the ballot claimed it could tell
        public int RefusedButRight = 0;     // top right, but the ballot refused to commit
        public int Committed = 0;           // days the ballot said it could tell apart
        public int CommittedRight = 0;      // …and was right. This is the number that matters.
        public Dictionary<double, int> Errors = new();   // hours off, for the ones it missed
        /// How often each signal spoke. A signal that is silent everywhere means
        /// missing data, not agreement — and a score measured without it is not a
        /// score of the design (BUILDLOG §4, suspect the instrument first).
        public Dictionary<string, int> Spoke = new();
    }

    public sealed class EmptyException : Exception
    {
        public EmptyException() : base("empty") { }
    }

    public static Score Run(string catalogPath)
    {
        var s = new Score();
        using var c = new Catalog(catalogPath);

        var inputs = Pipeline.Claims(c);   // exactly what the app resolves
        if (inputs.Count == 0) throw new EmptyException();

        // Resolve from scratch rather than trusting the stored resolution, so the
        // back-test measures the current code and not a previous run's output.
        var (resolved, _) = Resolver.Resolve(inputs);
        var ix = Resolver.Index(inputs, resolved);

        // Only days the *file itself* dated AND zoned are ground truth. A day zoned
        // by inference is the ballot's own kind of guess, so scoring against it
        // would be marking its homework with its own answers.
        // A day whose own files disagree about their offset has no single right
        // answer, so it is excluded rather than scored against a coin toss.
        var tags = new Dictionary<int, Dictionary<double, int>>();
        foreach (var r in resolved)
        {
            if (!(r.ZoneSource == "tag" && r.TimeSource == "exif")) continue;
            if (Resolver.DayNumber(r.LocalTime) is not { } d || r.UtcOffset is not { } o) continue;
            if (!tags.TryGetValue(d, out var per)) tags[d] = per = new Dictionary<double, int>();
            var off = Resolver.OffsetSeconds(o);
            per[off] = per.GetValueOrDefault(off) + 1;
        }
        var truth = new Dictionary<int, double>();
        foreach (var (day, offsets) in tags)
        {
            if (offsets.Count > 1) { s.Contradictory += 1; continue; }
            truth[day] = offsets.Keys.First();
        }

        foreach (var (day, actual) in truth.OrderBy(kv => kv.Key))
        {
            if (Resolver.Context(day, ix, hiding: new HashSet<int> { day }) is not { } ctx) continue;
            var b = Ballot.Rank(ctx);
            if (b.Ranked.Count == 0) { s.Skipped += 1; continue; }
            var best = b.Ranked[0];
            s.Days += 1;
            foreach (var name in best.PerSignal.Select(x => x.Item1)) s.Spoke[name] = s.Spoke.GetValueOrDefault(name) + 1;
            var right = Math.Abs(best.Offset - actual) < 60;
            if (!b.Indistinguishable)
            {
                s.Committed += 1;
                if (right) s.CommittedRight += 1;
            }
            if (right)
            {
                s.Top += 1;
                if (b.Indistinguishable) s.RefusedButRight += 1;
            }
            else
            {
                if (!b.Indistinguishable) s.ConfidentlyWrong += 1;
                var hours = Math.Round((best.Offset - actual) / 3600 * 4, MidpointRounding.AwayFromZero) / 4;
                s.Errors[hours] = s.Errors.GetValueOrDefault(hours) + 1;
            }
            if (b.Ranked.Any(x => Math.Abs(x.Offset - actual) < 60)) s.Offered += 1;
        }
        return s;
    }

    /// The daylight signal ships with a shape nothing has validated. This tries a
    /// few and prints what each one actually scores on this collection, so the
    /// default is a measurement rather than a preference.
    public static void SweepDaylight(string catalogPath)
    {
        var shapes = new (string, double, double)[]
        {
            ("off",              0,  0),
            ("peak ±4h (v1)",    0,  4),
            ("plateau 1 / 6",    1,  6),
            ("plateau 2 / 8",    2,  8),
            ("plateau 3 / 9",    3,  9),
            ("plateau 4 / 12",   4, 12),
            ("plateau 6 / 12",   6, 12),
        };
        Console.WriteLine("\ndaylight signal shape        top pick   offered   confidently wrong");
        foreach (var (name, plateau, cutoff) in shapes)
        {
            Ballot.DaylightPlateau = plateau;
            Ballot.DaylightCutoff = cutoff;
            var s = Run(catalogPath);
            string Pct(int n) => s.Days > 0 ? Fmt.F($"{(double)n * 100 / s.Days:0.0}%") : "—";
            Console.WriteLine(Fmt.F($"  {name,-26} {Pct(s.Top),8}  {Pct(s.Offered),8}  {Pct(s.ConfidentlyWrong),8}"));
        }
        Ballot.DaylightPlateau = 4; Ballot.DaylightCutoff = 12;
    }

    public static void Report(Score s)
    {
        string Pct(int n) => s.Days > 0 ? Fmt.F($"{(double)n * 100 / s.Days:0.0}%") : "—";
        var ofCommitted = s.Committed > 0 ? Fmt.F($"{(double)s.CommittedRight * 100 / s.Committed:0.0}%") : "—";
        Console.WriteLine(string.Join("\n", new[]
        {
            "",
            "timezone ballot, back-tested on days whose zone is known",
            $"  days scored          {s.Days}",
            $"  days excluded        {s.Contradictory}  (files on the day disagree)",
            $"  silent (no signal)   {s.Skipped}",
            $"  top pick right       {s.Top}  ({Pct(s.Top)})",
            $"  right answer offered {s.Offered}  ({Pct(s.Offered)})",
            $"  confidently wrong    {s.ConfidentlyWrong}  ({Pct(s.ConfidentlyWrong)})",
            $"  right but refused    {s.RefusedButRight}  ({Pct(s.RefusedButRight)})",
            "",
            $"  committed to an answer {s.Committed}  ({Pct(s.Committed)} of days scored)",
            $"  …and was right         {s.CommittedRight}  ({ofCommitted} of those)",
        }));
        var names = new[] { "Neighbouring day", "Time of day", "Daylight", "This camera", "Filename" };
        Console.WriteLine("  signals that spoke: "
              + string.Join("  ", names.Select(n => $"{n} {Pct(s.Spoke.GetValueOrDefault(n))}")));
        if (s.Errors.Count > 0)
        {
            var worst = s.Errors.OrderByDescending(kv => kv.Value).Take(6);
            Console.WriteLine("  when wrong, by hours off: "
                  + string.Join("  ", worst.Select(kv => Fmt.F($"{kv.Key:+0.00;-0.00}h ×{kv.Value}"))));
        }
        // M6's gate, stated out loud rather than buried in a pass/fail.
        var committedPct = s.Committed > 0 ? (double)s.CommittedRight * 100 / s.Committed : 0;
        var offeredPct = s.Days > 0 ? (double)s.Offered * 100 / s.Days : 0;
        Console.WriteLine($"  M6 gate: when it commits, right ≥95% — {(committedPct >= 95 ? "MET" : "NOT MET")} "
              + "(" + Fmt.F($"{committedPct:0.0}%") + ");  "
              + $"truth among the three offered ≥95% — {(offeredPct >= 95 ? "MET" : "NOT MET")} "
              + "(" + Fmt.F($"{offeredPct:0.0}%") + ")");
    }
}
