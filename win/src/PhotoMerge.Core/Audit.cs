namespace PhotoMerge;

/// Contradictions in the resolved timezones (PLAN §11, M5: "zone audit reports 0").
///
/// A contradiction is not a guess being wrong somewhere unknown; it is two pieces of
/// the result that cannot both be true. Three checks, all built on geography,
/// because a timezone is a property of a place and a time:
///  1. **Same place, same half hour, two offsets.** Nobody changes timezone without
///     moving. Exactly one hour apart around a DST change is named as such. Which
///     one is wrong is settled by the place's civil time where a town is near, else
///     by the photographs around them.
///  2. **An offset the place's clock disputes.** A photograph measured within 25 km
///     of a town, recording an offset that town's clocks did not show at that
///     instant (GeoNames zone + the system tz database, offline).
///  3. **An offset the place itself disputes.** Where no town is near but several
///     photographs taken in the same spot that month record their own offset and
///     agree, one that says otherwise is flagged.
///
/// Whole sessions go wrong together — a camera left on home time tags forty
/// photographs in a row — so a majority is only trusted where the clock is unknown.
public static class Audit
{
    public sealed record Finding
    {
        public enum Kind { SamePlaceTwoZones, PlaceClock, PlaceDisagrees }

        /// Swift's `kind`. A C# member cannot share the name of a type nested beside
        /// it, so the property takes the `Value` suffix and the enum keeps its name.
        public Kind KindValue { get; init; }
        public int ClusterID { get; init; }
        public int? Other { get; init; }                // the photograph it contradicts, when there is one
        public string Offset { get; init; } = "";
        public string Expected { get; init; } = "";
        public string Note { get; init; } = "";
        public string Id => $"{KindValue.RawValue()}|{ClusterID}|{Other ?? 0}";
    }

    public static string RawValue(this Finding.Kind k) => k switch
    {
        Finding.Kind.SamePlaceTwoZones => "same place, same half hour, two timezones",
        Finding.Kind.PlaceClock => "clocks there showed a different timezone",
        _ => "the place records a different timezone",
    };

    public static Finding.Kind? KindFrom(string? s) => s switch
    {
        "same place, same half hour, two timezones" => Finding.Kind.SamePlaceTwoZones,
        "clocks there showed a different timezone" => Finding.Kind.PlaceClock,
        "the place records a different timezone" => Finding.Kind.PlaceDisagrees,
        _ => null,
    };

    public const double WindowSeconds = 1800.0;
    public const double NearKM = 50.0;

    /// How many placed photographs within the window and distance of `r` record `offset`.
    public static int Support(string offset, Resolver.Resolved near, IReadOnlyList<Resolver.Resolved> @in)
    {
        var r = near;
        return @in.Count(x => x.UtcOffset == offset && Math.Abs(x.Instant!.Value - r.Instant!.Value) <= WindowSeconds
                              && Resolver.HaversineKM(r.Lat!.Value, r.Lon!.Value, x.Lat!.Value, x.Lon!.Value) <= NearKM);
    }

    /// The civil offset at a photograph's measured place and instant; nil when the
    /// place was inferred (it may be a day's or folder's place, not this photo's) or
    /// no town is within 25 km.
    public static string? CivilOffset(Resolver.Resolved r)
    {
        if (!Resolver.ReadPlace(r.PlaceSource) || r.Lat is not { } la || r.Lon is not { } lo || r.Instant is not { } i) return null;
        return Gazetteer.CivilOffset(la, lo, at: i);
    }
    /// A zone a person set is theirs; the audit points out contradictions, not choices.
    public static bool Personal(string zoneSource) => zoneSource.StartsWith("you ", StringComparison.Ordinal);

    private readonly record struct Obs(double Lat, double Lon, string Month, string Off);

    /// `String(r.localTime?.prefix(7) ?? "")`
    private static string Month(Resolver.Resolved r) =>
        r.LocalTime is { } t ? (t.Length > 7 ? t[..7] : t) : "";

    public static List<Finding> Zones(IReadOnlyList<Resolver.Resolved> rs)
    {
        var out_ = new List<Finding>();
        var placed = rs.Where(x => x.Instant != null && x.UtcOffset != null && x.Lat != null)
            .OrderBy(x => x.Instant!.Value).ToList();

        // 1. neighbours in time, near in space, different offsets
        for (var i = 0; i < placed.Count; i++)
        {
            var a = placed[i];
            var j = i + 1;
            while (j < placed.Count && placed[j].Instant!.Value - a.Instant!.Value <= WindowSeconds)
            {
                var b = placed[j]; j += 1;
                if (a.UtcOffset == b.UtcOffset
                    || !(Resolver.HaversineKM(a.Lat!.Value, a.Lon!.Value, b.Lat!.Value, b.Lon!.Value) <= NearKM)) continue;
                var gap = Math.Abs(Resolver.OffsetSeconds(a.UtcOffset) - Resolver.OffsetSeconds(b.UtcOffset));
                // The place's own clock decides, if a town is near. Failing that, blame the
                // one whose zone was worked out, if only one was. Otherwise the photographs
                // around them decide: the offset fewer of them share is the odd one out.
                // A tie cannot be settled here, so both are put to the person.
                bool aRead = Resolver.ReadZone(a.ZoneSource), bRead = Resolver.ReadZone(b.ZoneSource);
                var civil = CivilOffset(a) ?? CivilOffset(b);
                List<(Resolver.Resolved, Resolver.Resolved)> blame;
                if (civil is { } c && (a.UtcOffset == c) != (b.UtcOffset == c)) { blame = a.UtcOffset == c ? new() { (b, a) } : new() { (a, b) }; }
                else if (aRead != bRead) { blame = aRead ? new() { (b, a) } : new() { (a, b) }; }
                else
                {
                    int sa = Support(a.UtcOffset!, near: a, @in: placed), sb = Support(b.UtcOffset!, near: a, @in: placed);
                    blame = sa < sb ? new() { (a, b) } : sb < sa ? new() { (b, a) } : new() { (a, b), (b, a) };
                }
                foreach (var (bad, good) in blame)
                {
                    out_.Add(new Finding
                    {
                        KindValue = Finding.Kind.SamePlaceTwoZones, ClusterID = bad.ClusterID, Other = good.ClusterID,
                        Offset = bad.UtcOffset!, Expected = good.UtcOffset!,
                        Note = gap == 3600 ? L("one hour apart — a daylight-saving change, or a clock not updated")
                                           : L($"{(int)(Math.Abs(bad.Instant!.Value - good.Instant!.Value) / 60)} minutes and {(int)Resolver.HaversineKM(a.Lat!.Value, a.Lon!.Value, b.Lat!.Value, b.Lon!.Value)} km apart"),
                    });
                }
            }
        }

        // 2. the place's clock: measured near a town, an offset its clocks never showed
        foreach (var r in placed)
        {
            if (Personal(r.ZoneSource)) continue;
            if (CivilOffset(r) is not { } c || c == r.UtcOffset) continue;
            out_.Add(new Finding
            {
                KindValue = Finding.Kind.PlaceClock, ClusterID = r.ClusterID, Other = null,
                Offset = r.UtcOffset!, Expected = c,
                Note = L($"clocks near {Gazetteer.Describe(r.Lat!.Value, r.Lon!.Value) ?? "there"} showed {c} at that moment"),
            });
        }

        // 3. the place's own record, where no town is near to say, from photographs that carry their offset
        var obs = new List<Obs>();
        foreach (var r in placed)
        {
            if (!(Resolver.ReadZone(r.ZoneSource) && Resolver.ReadPlace(r.PlaceSource))) continue;
            obs.Add(new Obs(r.Lat!.Value, r.Lon!.Value, Month(r), r.UtcOffset!));
        }
        // bucket by ~0.5° cells so this stays linear
        var cells = new Dictionary<string, List<Obs>>();
        string Cell(double la, double lo) => $"{(int)Math.Floor(la * 2)},{(int)Math.Floor(lo * 2)}";
        foreach (var o in obs)
        {
            var k = Cell(o.Lat, o.Lon);
            if (!cells.TryGetValue(k, out var list)) cells[k] = list = new List<Obs>();
            list.Add(o);
        }
        foreach (var r in placed)
        {
            if (Personal(r.ZoneSource) || CivilOffset(r) != null) continue;
            var month = Month(r);
            var tally = new Dictionary<string, int>();
            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    var k = $"{(int)Math.Floor(r.Lat!.Value * 2) + dx},{(int)Math.Floor(r.Lon!.Value * 2) + dy}";
                    if (!cells.TryGetValue(k, out var list)) continue;
                    foreach (var o in list)
                    {
                        if (o.Month == month
                            && Resolver.HaversineKM(r.Lat!.Value, r.Lon!.Value, o.Lat, o.Lon) <= NearKM)
                            tally[o.Off] = tally.GetValueOrDefault(o.Off) + 1;
                    }
                }
            }
            // only a clear, consistent record may dispute: three or more, unanimous
            if (tally.Count != 1) continue;
            var (off, n) = tally.First();
            if (n < 3 || off == r.UtcOffset) continue;
            out_.Add(new Finding
            {
                KindValue = Finding.Kind.PlaceDisagrees, ClusterID = r.ClusterID, Other = null,
                Offset = r.UtcOffset!, Expected = off,
                Note = L($"{n} photographs taken within {(int)NearKM} km that month all record {off}"),
            });
        }
        // one finding per photograph, the more specific first
        var seen = new HashSet<int>();
        return out_.Where(f => seen.Add(f.ClusterID)).ToList();
    }
}
