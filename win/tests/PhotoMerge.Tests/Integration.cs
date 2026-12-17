namespace PhotoMerge.Tests;

/// End-to-end run against the real catalog, without the UI. Used to test the
/// pipeline and to pre-populate the app for inspection.
public static class Integration
{
    public static string AppCatalogPath() => Path.Combine(Platform.AppDataDir(), "catalog.sqlite");

    public static void Run(string folder, int radius, string catalogPath, int? limit)
    {
        var t0 = Clock.Now();
        using var c = new Catalog(catalogPath);
        c.Transaction(() =>
        {
            c.Run("DELETE FROM member; DELETE FROM cluster; DELETE FROM file; DELETE FROM source;");
        });

        // --- source
        var sid = 0;
        c.Transaction(() =>
        {
            using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,?);");
            st.Bind(1, folder).Bind(2, Clock.Now()).Done();
            st.Close();
            sid = c.LastInsertRowID;
        });
        _ = sid;

        // --- scan and extract: the app's own stages
        var sr = Ingest.Scan(c, limit: limit);
        var tScan = Clock.Now();
        Console.WriteLine($"  scan     {sr.Seen} files in {FmtSpan(t0, tScan)}");
        var workers = Ingest.Workers;
        var er = Ingest.Extract(c, workers: workers);
        var facts = er.Done;
        if (er.Failed > 0) Console.WriteLine($"           {er.Failed} could not be opened");
        var tExtract = Clock.Now();
        var rate = facts / (tExtract - tScan);
        Console.WriteLine($"  extract  {facts} files in {FmtSpan(tScan, tExtract)}  ({(long)rate} files/s, {workers} workers)");

        // --- cluster and resolve: the app's own stages, not a copy of them
        var rep = Pipeline.Cluster(c, radius: radius);
        var tCluster = Clock.Now();
        var res = Pipeline.Resolve(c);
        var rstats = res.Stats;
        var tResolve = Clock.Now();
        var n = Math.Max(1, res.Resolved.Count);
        Console.WriteLine($"  cluster  {rep.Assets} assets from {rep.Images + rep.Videos} files in {FmtSpan(tExtract, tCluster)}");
        Console.WriteLine($"           tier A {rep.TierA} · tier B {rep.TierB} · tier C {rep.TierC} · tier D {rep.TierD}");
        Console.WriteLine($"           videos {rep.Videos} → {rep.Recordings} recordings");
        Console.WriteLine($"           {rep.Duplicates} duplicates, {Bytes(rep.Wasted)} recoverable");
        Console.WriteLine($"           longest chain: {rep.LongestChain}");
        Console.WriteLine($"  resolve  {res.Resolved.Count} photographs in {FmtSpan(tCluster, tResolve)}");
        Console.WriteLine($"           dated {rstats.Dated * 100 / n}% · zoned {rstats.Zoned * 100 / n}% · located {rstats.Located * 100 / n}%");
        Console.WriteLine($"           time: exif {rstats.TimeFromExif} · mtime {rstats.TimeFromMtime} · batch downgraded {rstats.BatchDowngraded}");
        Console.WriteLine($"           zone: tag {rstats.ZoneFromTag} · from place {rstats.ZoneFromPlace} · from neighbour {rstats.ZoneFromNeighbour} · chosen {rstats.ZoneFromYou}");
        Console.WriteLine($"           place: measured {rstats.PlaceMeasured} · same-day {rstats.PlaceFromDay} · nearest {rstats.PlaceFromNeighbour} · declined {rstats.DeclinedDaySpansTooFar}");
        Console.WriteLine($"  total    {FmtSpan(t0, Clock.Now())}");
    }

    /// The radius dial's effect on a folder, through the same stages the app runs.
    public static void RadiusSweep(string folder, int? limit)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pm-sweep-{Guid.NewGuid().ToString().ToUpperInvariant()}");
        var tmp = Paths.Join(dir, "c.sqlite");
        Catalog? c = null;
        try
        {
            c = new Catalog(tmp);
            c.Transaction(() =>
            {
                using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,0);");
                st.Bind(1, folder).Done();
            });
            Ingest.Scan(c, limit: limit);
            Ingest.Extract(c, workers: Ingest.Workers);
            var pv = Preview.Radii(Pipeline.ImageItems(c), new List<int> { 0, 1, 2, 3, 4, 5, 6, 8 });
            Console.WriteLine("radius  duplicates  merged  put-to-you  rejected  bursts  longest chain");
            foreach (var r in pv.Rows)
            {
                Console.WriteLine(Fmt.F($"{r.Radius,-7} {r.Duplicates,-11} {r.Merged,-7} {r.Variants,-11} {r.Rejected,-9} {r.Bursts,-7} {r.LongestChain}"));
            }
        }
        finally
        {
            try { c?.Dispose(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// Swift's `fmt(_:_:)` — renamed, because `Fmt` is the engine's formatting class.
    public static string FmtSpan(double a, double b) => Fmt.F($"{b - a:0.0}s");

    public static string Bytes(long n) => Format.ByteString(n);
}
