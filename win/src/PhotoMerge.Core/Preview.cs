namespace PhotoMerge;

/// What a dial *would* do to this collection, before anything is applied
/// (PLAN §8). Pure functions over data already in memory: a preview can never
/// write, and the same code path the real run uses produces the numbers.
public static class Preview
{
    // MARK: matching radius

    public sealed record RadiusRow
    {
        public int Radius { get; init; }
        public int Duplicates { get; set; } = 0;          // extra copies that would be merged
        public int Merged { get; set; } = 0;              // tier C pairs confirmed by the pixels
        public int Variants { get; set; } = 0;            // pairs that would be put to you
        public int Rejected { get; set; } = 0;            // look-alikes the pixels threw out
        public int Bursts { get; set; } = 0;              // candidates separated by capture instant
        public int LongestChain { get; set; } = 1;
        public int Id => Radius;
    }

    public sealed record RadiusResult
    {
        public List<RadiusRow> Rows { get; set; } = new();
        /// For each radius, the pairs it would merge or ask about, weakest first —
        /// the samples a person should look at before trusting the setting.
        public Dictionary<int, List<Clusterer.Pair>> Samples { get; set; } = new();
    }

    public static RadiusResult Radii(IReadOnlyList<Clusterer.Item> items, IReadOnlyList<int> radii,
                                     Dictionary<Clusterer.PairKey, bool>? decisions = null)
    {
        var @out = new RadiusResult();
        foreach (var r in radii)
        {
            var rep = Clusterer.Cluster(items, radius: r, decisions: decisions);
            var row = new RadiusRow { Radius = r };
            row.Duplicates = rep.Groups.Sum(g => Math.Max(0, g.Members.Count - 1));
            row.LongestChain = Math.Max(1, rep.LongestChain);
            foreach (var p in rep.Pairs)
            {
                switch (p.OutcomeValue)
                {
                    case Clusterer.Pair.Outcome.Merged: row.Merged += 1; break;
                    case Clusterer.Pair.Outcome.Variant: row.Variants += 1; break;
                    case Clusterer.Pair.Outcome.Rejected: row.Rejected += 1; break;
                    case Clusterer.Pair.Outcome.Burst: row.Bursts += 1; break;
                    default: break;
                }
            }
            @out.Rows.Add(row);
            @out.Samples[r] = WeakestFirst(rep.Pairs.Where(p =>
                p.OutcomeValue == Clusterer.Pair.Outcome.Merged || p.OutcomeValue == Clusterer.Pair.Outcome.Variant).ToList());
        }
        return @out;
    }

    /// What the setting *does* comes first: merges, the one nearest the threshold
    /// first, since that is the one that could be wrong. Then what it would *ask*,
    /// most alike first — the ones a person is likeliest to call the same.
    public static List<Clusterer.Pair> WeakestFirst(IReadOnlyList<Clusterer.Pair> ps)
    {
        return ps
            .OrderBy(p => p.OutcomeValue == Clusterer.Pair.Outcome.Merged ? 0 : 1)
            // merges: largest difference first; the rest: smallest first
            .ThenBy(p => p.OutcomeValue == Clusterer.Pair.Outcome.Merged ? -(p.MaeHi ?? 0) : (p.MaeHi ?? 0))
            .ThenBy(p => p.A)
            .ThenBy(p => p.B)
            .ToList();
    }

    // MARK: place dials

    /// C# cannot have a nested type and a property of the same name, so the Swift
    /// property `kind` is `KindValue` here; the enum keeps its name.
    public sealed record PlaceChange
    {
        public enum Kind { Gained, Lost, Moved }
        public int ClusterID { get; init; }
        public string? LocalTime { get; init; }
        public Kind KindValue { get; init; }
        public string Before { get; init; } = "";          // provenance before
        public string After { get; init; } = "";           // provenance after
        public double? Km { get; init; }                   // how far it moved, when it moved
        public int Id => ClusterID;
    }

    public static string RawValue(this PlaceChange.Kind k) => k switch
    {
        PlaceChange.Kind.Gained => "gained",
        PlaceChange.Kind.Lost => "lost",
        PlaceChange.Kind.Moved => "moved",
        _ => "",
    };

    public static PlaceChange.Kind? KindFrom(string? s) => s switch
    {
        "gained" => PlaceChange.Kind.Gained,
        "lost" => PlaceChange.Kind.Lost,
        "moved" => PlaceChange.Kind.Moved,
        _ => null,
    };

    public sealed record PlaceResult
    {
        public int Located { get; set; } = 0;
        public int SameDay { get; set; } = 0;
        public int Nearest { get; set; } = 0;
        public int Declined { get; set; } = 0;
        public List<PlaceChange> Changes { get; set; } = new();

        public bool Equals(PlaceResult? other) =>
            other is not null && Located == other.Located && SameDay == other.SameDay
            && Nearest == other.Nearest && Declined == other.Declined
            && Changes.SequenceEqual(other.Changes);

        public override int GetHashCode() => HashCode.Combine(Located, SameDay, Nearest, Declined, Changes.Count);
    }

    /// Resolve with `candidate` and report what differs from `current`, riskiest
    /// first: places gained on the thinnest evidence, then the ones that moved.
    public static PlaceResult Places(IReadOnlyList<Resolver.Input> inputs, Dictionary<int, string> picks,
                                     IReadOnlyList<Resolver.Resolved> current, Resolver.Params candidate)
    {
        var (res, st) = Resolver.Resolve(inputs, picks: picks, @params: candidate);
        var r = new PlaceResult
        {
            Located = st.Located, SameDay = st.PlaceFromDay,
            Nearest = st.PlaceFromNeighbour, Declined = st.DeclinedDaySpansTooFar,
        };
        var before = new Dictionary<int, Resolver.Resolved>();
        foreach (var x in current) before[x.ClusterID] = x;
        foreach (var a in res)
        {
            if (!before.TryGetValue(a.ClusterID, out var b)) continue;
            if (b.Lat == null && a.Lat != null)
            {
                r.Changes.Add(new PlaceChange
                {
                    ClusterID = a.ClusterID, LocalTime = a.LocalTime, KindValue = PlaceChange.Kind.Gained,
                    Before = b.PlaceSource, After = a.PlaceSource, Km = null,
                });
            }
            else if (b.Lat != null && a.Lat == null)
            {
                r.Changes.Add(new PlaceChange
                {
                    ClusterID = a.ClusterID, LocalTime = a.LocalTime, KindValue = PlaceChange.Kind.Lost,
                    Before = b.PlaceSource, After = a.PlaceSource, Km = null,
                });
            }
            else if (b.Lat != null && a.Lat != null)
            {
                var km = Resolver.HaversineKM(b.Lat!.Value, b.Lon!.Value, a.Lat!.Value, a.Lon!.Value);
                if (km > 0.05)
                {
                    r.Changes.Add(new PlaceChange
                    {
                        ClusterID = a.ClusterID, LocalTime = a.LocalTime, KindValue = PlaceChange.Kind.Moved,
                        Before = b.PlaceSource, After = a.PlaceSource, Km = km,
                    });
                }
            }
        }
        var order = new Dictionary<PlaceChange.Kind, int>
        {
            [PlaceChange.Kind.Gained] = 0, [PlaceChange.Kind.Moved] = 1, [PlaceChange.Kind.Lost] = 2,
        };
        r.Changes = r.Changes
            .OrderBy(x => order[x.KindValue])
            .ThenByDescending(x => x.Km ?? 0)
            .ThenBy(x => x.ClusterID)
            .ToList();
        return r;
    }
}
