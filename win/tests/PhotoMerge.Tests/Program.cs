using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoMerge.Tests;

// Headless test harness. Exercises the engine's pure parts against real files and
// against hand-built cases from INHERITED.md. No UI, no actors.
public static class Program
{
    /// The gazetteer's data lives in the Mac app's resources. Found by walking up
    /// from the test binary, unless PM_PLACES already names one.
    private static void LocatePlaces()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PM_PLACES"))) return;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "app", "Resources", "places.tsv");
            if (File.Exists(p)) { Environment.SetEnvironmentVariable("PM_PLACES", p); return; }
        }
    }

    private static Catalog WithSource(string catalogPath, string folder)
    {
        var c = new Catalog(catalogPath);
        c.Transaction(() =>
        {
            using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,0);");
            st.Bind(1, folder).Done();
        });
        return c;
    }

    public static int Main(string[] argv)
    {
        LocatePlaces();
        // Swift's arguments start with the program's own name; keeping that slot
        // keeps every index below the same as in main.swift.
        var args = new List<string> { "PhotoMerge.Tests" };
        args.AddRange(argv);
        // Unbuffered, so a hang shows where it is: block-buffered output to a file stops at
        // an arbitrary flush boundary, not at the test that is stuck.
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });

        // `recycle` — the real Recycle Bin (Windows only): a file goes in, is found there by
        // its record, and comes back. Run by CI on a Windows machine.
        if (args.Count > 1 && args[1] == "recycle")
        {
            if (!Platform.IsWindows) { Console.WriteLine("recycle: Windows only, skipped"); return 0; }
            var dir = Path.Combine(Path.GetTempPath(), "pm-recycle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, "IMG 0001 é.jpg");
            File.WriteAllText(f, "photo");
            var where = Platform.Trash(f);
            Console.WriteLine($"recycled to {where}");
            if (File.Exists(f)) { Console.WriteLine("FAIL: still in place"); return 1; }
            if (string.IsNullOrEmpty(where) || !File.Exists(where)) { Console.WriteLine("FAIL: not found in the Recycle Bin"); return 1; }
            Platform.Untrash(where, f);
            if (!File.Exists(f) || File.ReadAllText(f) != "photo") { Console.WriteLine("FAIL: not put back"); return 1; }
            if (File.Exists(where)) { Console.WriteLine("FAIL: still in the Recycle Bin"); return 1; }
            Directory.Delete(dir, true);
            Console.WriteLine("recycle: PASS");
            return 0;
        }

        // `analyse <folder> [radius]` runs the real pipeline into the app's catalog.
        // `sweep <folder> [limit]`    reports the radius dial's effect on this collection.
        if (args.Count > 2 && args[1] == "analyse")
        {
            var r = args.Count > 3 ? Fmt.ParseInt(args[3]) ?? 4 : 4;
            Console.WriteLine($"analysing {args[2]} at radius {r}");
            Integration.Run(folder: args[2], radius: r,
                            catalogPath: Integration.AppCatalogPath(), limit: null);
            Console.WriteLine($"\nwritten to {Integration.AppCatalogPath()}");
            return 0;
        }
        // `resume` runs the app's own stages on the app's catalog — scan, read what is
        // unread, group, resolve — without wiping anything, exactly as ⌘R does.
        if (args.Count > 1 && args[1] == "resume")
        {
            using var c = new Catalog(Integration.AppCatalogPath());
            var t0 = Clock.Now();
            var sr = Ingest.Scan(c);
            var er = Ingest.Extract(c, workers: Ingest.Workers);
            var rep = Pipeline.Cluster(c, radius: Pipeline.Radius(c));
            var res = Pipeline.Resolve(c);
            var s = res.Stats; var n = Math.Max(1, res.Resolved.Count);
            Console.WriteLine($"scan: {sr.Seen} seen, {sr.Added} new, {sr.Changed} changed, {sr.Removed} gone");
            Console.WriteLine(Fmt.F($"read: {er.Done} ({er.Failed} could not be opened) in {Clock.Now() - t0:0}s"));
            Console.WriteLine($"groups: {rep.Assets} assets, {rep.Duplicates} duplicates");
            Console.WriteLine($"time: exif {s.TimeFromExif} · filename {s.TimeFromName} · instant {s.TimeFromInstant} · mtime {s.TimeFromMtime}");
            Console.WriteLine($"zone: tag {s.ZoneFromTag} · derived {s.ZoneDerived} · place {s.ZoneFromPlace} · neighbour {s.ZoneFromNeighbour} · yours {s.ZoneFromYou}  → {s.Zoned * 100 / n}% zoned");
            return 0;
        }
        // `cells <a> <b> [<a> <b> …]` — what the matcher measures between two stills (a diagnostic)
        if (args.Count > 3 && args[1] == "cells")
        {
            var i = 2;
            while (i + 1 < args.Count)
            {
                var fa = Extractor.Extract(args[i], isImage: true);
                var fb = Extractor.Extract(args[i + 1], isImage: true);
                if (fa?.Thumb is { } ta && fb?.Thumb is { } tb)
                {
                    var m = Clusterer.Measure(ta, tb);
                    var d = System.Numerics.BitOperations.PopCount((fa.Dhash64 ?? 0) ^ (fb.Dhash64 ?? 0));
                    var verdict = Clusterer.Verify(ta, tb).ToString();
                    verdict = char.ToLowerInvariant(verdict[0]) + verdict[1..];
                    Console.WriteLine(Fmt.F($"dhash {d,2}  hi {m.Hi,5:0.00}  lo {m.Lo,5:0.00}  worst {Clusterer.WorstCell(ta, tb),6:0.00}  {verdict}  {(fa.PixelHash == fb.PixelHash ? "same-pixels" : "-")}  |  {Paths.FileName(args[i + 1])}"));
                }
                else Console.WriteLine($"unreadable: {args[i]} {args[i + 1]}");
                i += 2;
            }
            return 0;
        }
        // `vdet <file>` — is video fingerprinting deterministic? (a diagnostic)
        if (args.Count > 2 && args[1] == "vdet")
        {
            var u = args[2];
            for (var k = 0; k < 3; k++)
            {
                if (VideoExtractor.Extract(u) is { } v)
                    Console.WriteLine($"{Fmt.Swift(v.Duration)} [{string.Join(", ", v.Frames.Select(f => "\"" + f.ToString("x") + "\""))}]");
            }
            return 0;
        }
        // `audit` — zone contradictions in the app's catalog
        if (args.Count > 1 && args[1] == "audit")
        {
            using var c = new Catalog(Integration.AppCatalogPath());
            var res = Resolver.Resolve(Pipeline.Claims(c), picks: Pipeline.Picks(c), @params: Pipeline.Params(c)).Out;
            var f = Audit.Zones(res);
            Console.WriteLine($"{f.Count} contradictions");
            // `audit dump` lists every flagged asset, for comparing two runs
            if (args.Count > 2 && args[2] == "dump")
            {
                foreach (var x in f.OrderBy(x => x.ClusterID)) Console.WriteLine($"{x.ClusterID} {x.Offset} {x.Expected} {x.KindValue.RawValue()}");
                return 0;
            }
            var src = f.GroupBy(x => res.FirstOrDefault(y => y.ClusterID == x.ClusterID)?.ZoneSource ?? "?").ToDictionary(g => g.Key, g => g.Count());
            Console.WriteLine("blamed zone came from: " + string.Join(", ", src.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} ×{kv.Value}")));
            foreach (var x in f.Take(12)) Console.WriteLine($"  [{x.KindValue.RawValue()}] asset {x.ClusterID} vs {x.Other ?? 0}: {x.Offset} vs {x.Expected} — {x.Note}");
            var kinds = f.GroupBy(x => $"{x.Offset} vs {x.Expected}").ToDictionary(g => g.Key, g => g.Count());
            var years = new Dictionary<string, int>(); var models = new Dictionary<string, int>(); var dayChanges = 0;
            foreach (var x in f)
            {
                if (res.FirstOrDefault(y => y.ClusterID == x.ClusterID) is not { } r || r.LocalTime is not { } t || r.Instant is not { } i) continue;
                var year = t.Length > 4 ? t[..4] : t;
                years[year] = years.GetValueOrDefault(year) + 1;
                var @fixed = Resolver.WallClock(i, offset: Resolver.OffsetSeconds(x.Expected));
                string Day(string v) => v.Length > 10 ? v[..10] : v;
                if (Day(@fixed) != Day(t)) dayChanges += 1;
            }
            if (c.TryPrepare($"SELECT COALESCE(f.model,'(no camera)') FROM member m JOIN file f ON f.id=m.file_id WHERE m.role='canonical' AND m.cluster_id IN ({string.Join(",", f.Select(x => x.ClusterID.ToString()))});") is { } st)
            {
                while (st.Step()) { var k = st.Text(0) ?? ""; models[k] = models.GetValueOrDefault(k) + 1; }
                st.Close();
            }
            Console.WriteLine("years: " + string.Join(", ", years.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} ×{kv.Value}")));
            Console.WriteLine("cameras: " + string.Join(", ", models.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key} ×{kv.Value}")));
            Console.WriteLine($"corrected, {dayChanges} of {f.Count} would move to a different calendar day");
            Console.WriteLine("by pattern: " + string.Join(", ", kinds.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key} ×{kv.Value}")));
            return 0;
        }
        // Crash tests (Tests/crash_test.sh), one step each on an existing catalog so a run
        // can be killed and the next resumed:
        //   prep <folder> <catalog>      read, group and resolve into a new catalog
        //   actc <catalog> <out>         write the clean library (resumes)
        //   undoc <catalog> <out>        remove what was written
        //   tidyc <catalog> <trash-dir>  move duplicates into <trash-dir> (a stand-in Trash)
        //   restorec <catalog> <trash-dir>  put them back
        if (args.Count > 3 && args[1] == "prep")
        {
            var catPath = args[3]; try { File.Delete(catPath); } catch { }
            using var c = WithSource(catPath, args[2]);
            Ingest.Scan(c); Ingest.Extract(c, workers: Ingest.Workers);
            var rep = Pipeline.Cluster(c, radius: 4); Pipeline.Resolve(c);
            Console.WriteLine($"{rep.Assets} assets, {rep.LivePhotos} live, {rep.Duplicates} duplicates"); return 0;
        }
        if (args.Count > 3 && args[1] == "actc")
        {
            using var c = new Catalog(args[2]);
            var r = Act.Run(c, root: args[3], workers: Ingest.Workers);
            Console.WriteLine($"planned {r.Planned}, written {r.Written}, already {r.AlreadyDone}, failed {r.Failed}");
            foreach (var (f, why) in r.Failures) Console.WriteLine($"  FAILED {Paths.FileName(f)}: {why}");
            return 0;
        }
        // `movec <catalog> <out>` — the same, building the library out of the originals and
        // removing each once its copy is verified. Only ever run on a drawn library.
        if (args.Count > 3 && args[1] == "movec")
        {
            using var c = new Catalog(args[2]);
            var r = Act.Run(c, root: args[3], mode: new Act.Mode { Move = true, Removal = Act.Removal.Delete, LookAlikes = true }, workers: Ingest.Workers);
            Console.WriteLine($"extras {r.Extras.Moved}, written {r.Written}, renamed {r.Moved}, released {r.Released}, already {r.AlreadyDone}, failed {r.Failed}, not released {r.NotReleased}");
            foreach (var (f, why) in r.Failures) Console.WriteLine($"  FAILED {Paths.FileName(f)}: {why}");
            foreach (var w in r.Extras.Reasons) Console.WriteLine("  extra: " + w);
            return 0;
        }
        if (args.Count > 3 && args[1] == "undoc")
        {
            using var c = new Catalog(args[2]);
            var r = Act.Undo(c, root: args[3]);
            Console.WriteLine($"removed {r.Removed}, changed {r.KeptChanged}, missing {r.Missing}"); return 0;
        }
        if (args.Count > 3 && args[1] == "tidyc")
        {
            var dir = args[3];
            using var c = new Catalog(args[2]);
            var r = Tidy.Run(c, trash: u =>
            {
                Directory.CreateDirectory(dir);
                var d = Paths.Join(dir, Paths.FileName(u)); var k = 2;
                while (File.Exists(d) || Directory.Exists(d))
                {
                    d = Paths.Join(dir, Paths.FileName(Paths.DropExt(u)) + $" {k}." + Paths.Ext(u)); k += 1;
                }
                File.Move(u, d); return d;
            }, trashFolder: _ => dir);
            Console.WriteLine($"moved {r.Moved}, skipped {r.Skipped}"); foreach (var w in r.Reasons) Console.WriteLine("  " + w); return 0;
        }
        if (args.Count > 3 && args[1] == "restorec")
        {
            var dir = args[3];
            using var c = new Catalog(args[2]);
            var r = Tidy.Restore(c, trashFolder: _ => dir);
            Console.WriteLine($"restored {r.Restored}, missing {r.Missing}, occupied {r.Occupied}"); return 0;
        }

        // `known <folder> <catalog> <out>` — the whole pipeline on a folder into a given
        // catalog, then a clean library into <out>; audit findings to <catalog>.audit.json.
        // Scored by Tests/check_known.py against the answers Tests/known_library.py wrote.
        if (args.Count > 4 && args[1] == "known")
        {
            var catPath = args[3];
            try { File.Delete(catPath); } catch { }
            using var c = WithSource(catPath, args[2]);
            var sr = Ingest.Scan(c); var er = Ingest.Extract(c, workers: Ingest.Workers);
            var rep = Pipeline.Cluster(c, radius: 4);
            var res = Pipeline.Resolve(c);
            var findings = Audit.Zones(res.Resolved).Select(x => new Dictionary<string, object>
            {
                ["cluster"] = x.ClusterID, ["offset"] = x.Offset,
                ["expected"] = x.Expected, ["kind"] = x.KindValue.RawValue(),
            }).ToList();
            File.WriteAllBytes(args[3] + ".audit.json", JsonSerializer.SerializeToUtf8Bytes(findings,
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            // a fifth argument `move` builds the library out of the originals instead — only
            // ever on a copy of the drawn library
            var mode = args.Count > 5 && args[5] == "move" ? new Act.Mode { Move = true, Removal = Act.Removal.Delete, LookAlikes = true } : Act.Mode.Copy;
            var act = Act.Run(c, root: args[4], mode: mode, workers: Ingest.Workers);
            Console.WriteLine($"scanned {sr.Seen}, read {er.Done} ({er.Failed} failed) → {rep.Assets} assets, {rep.LivePhotos} live, {rep.Duplicates} duplicates");
            Console.WriteLine($"wrote {act.Written}, failed {act.Failed}" + (mode.Move ? $", renamed {act.Moved}, extras removed {act.Extras.Moved}, originals removed {act.Released}, not removed {act.NotReleased}" : ""));
            foreach (var w in act.Extras.Reasons) Console.WriteLine("  extra left: " + w);
            foreach (var (f, why) in act.Failures) Console.WriteLine($"  FAILED {Paths.FileName(f)}: {why}");
            return 0;
        }
        // `plan` — what a merged copy of the app's catalog would contain. Writes nothing.
        if (args.Count > 1 && args[1] == "plan")
        {
            using var c = new Catalog(Integration.AppCatalogPath());
            var s = Act.SummaryValue(c, options: new Act.Options());
            Console.WriteLine($"{s.Photographs} photographs + {s.Clips} live clips = {s.Files} files, {Format.ByteString(s.Bytes)}");
            Console.WriteLine($"dates filled {s.DatesFilled} · places from sidecars {s.PlacesRead} · places worked out {s.PlacesWorkedOut} · zones worked out {s.ZonesWorkedOut}");
            Console.WriteLine($"undated {s.Undated} · named in UTC {s.InUTC}");
            var items = Act.Plan(c);
            // a suffix *after* the HHMMSS field — the time itself also ends in _digits
            var suffix = new Regex(@"_\d{6}Z?_\d+\.[a-z0-9]+$", RegexOptions.CultureInvariant);
            var collisions = items.Count(x => suffix.IsMatch(x.Target));
            Console.WriteLine($"same-second collisions given _N: {collisions}; distinct targets: {new HashSet<string>(items.Select(x => x.Target.ToLowerInvariant())).Count} of {items.Count}");
            foreach (var line in s.Sample) Console.WriteLine("  " + line);
            var sp = Act.Space(c, root: Path.Combine(Path.GetTempPath(), "photomerge-plan-probe"));
            Console.WriteLine($"space: need {Format.ByteString(sp.Need)}, free {Format.ByteString(sp.Free)} → {(sp.Need <= sp.Free ? "fits" : "refused")}");
            return 0;
        }
        // `act <folder> <out>` runs the whole thing on a folder into a fresh catalog, then
        // writes the merged copy to <out>: the end-to-end check on real files.
        if (args.Count > 3 && args[1] == "act")
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"pm-act-{Guid.NewGuid().ToString().ToUpperInvariant()}", "c.sqlite");
            using var c = WithSource(tmp, args[2]);
            Ingest.Scan(c); Ingest.Extract(c, workers: Ingest.Workers);
            var rep = Pipeline.Cluster(c, radius: 4); Pipeline.Resolve(c);
            Console.WriteLine($"{rep.Assets} photographs ({rep.LivePhotos} Live Photos, {rep.Duplicates} duplicates)");
            var t0 = Clock.Now();
            var r = Act.Run(c, root: args[3], workers: Ingest.Workers);
            Console.WriteLine(Fmt.F($"written {r.Written}, failed {r.Failed} in {Clock.Now() - t0:0.0}s"));
            foreach (var (f, why) in r.Failures.Take(10)) Console.WriteLine($"  FAILED {Paths.FileName(f)}: {why}");
            return 0;
        }
        // `regroup [radius]` re-runs grouping and resolution on the app's catalog, no rescan.
        if (args.Count > 1 && args[1] == "regroup")
        {
            using var c = new Catalog(Integration.AppCatalogPath());
            var r = args.Count > 2 ? Fmt.ParseInt(args[2]) ?? Pipeline.Radius(c) : Pipeline.Radius(c);
            var rep = Pipeline.Cluster(c, radius: r);
            Pipeline.Resolve(c);
            Console.WriteLine($"radius {r}: {rep.Assets} assets, {rep.Duplicates} duplicates, longest chain {rep.LongestChain}");
            if (c.TryPrepare("SELECT outcome, COUNT(*) FROM pair GROUP BY 1 ORDER BY 2 DESC;") is { } st)
            {
                while (st.Step()) Console.WriteLine($"  {st.Text(0) ?? ""}  {st.Int(1)}");
                st.Close();
            }
            return 0;
        }
        // `preview` times the dial previews on the app's catalog — they must feel live.
        if (args.Count > 1 && args[1] == "preview")
        {
            using var c = new Catalog(Integration.AppCatalogPath());
            var t = Clock.Now();
            var items = Pipeline.ImageItems(c);
            Console.WriteLine(Fmt.F($"load {items.Count} items          {Clock.Now() - t:0.00}s"));
            t = Clock.Now();
            var pv = Preview.Radii(items, new List<int> { 0, 2, 4, 6, 8 });
            Console.WriteLine(Fmt.F($"5 radii                  {Clock.Now() - t:0.00}s"));
            foreach (var r in pv.Rows)
            {
                Console.WriteLine($"  r{r.Radius}: dupes {r.Duplicates} merged {r.Merged} review {r.Variants} rejected {r.Rejected} bursts {r.Bursts} chain {r.LongestChain}");
            }
            t = Clock.Now();
            var inputs = Pipeline.Claims(c);
            var now = Resolver.Resolve(inputs, picks: Pipeline.Picks(c)).Out;
            Console.WriteLine(Fmt.F($"load + resolve           {Clock.Now() - t:0.00}s"));
            foreach (var (d, m) in new[] { (25.0, 60.0), (10, 30), (50, 120), (100, 240) })
            {
                t = Clock.Now();
                var p = new Resolver.Params(); p.DayRadiusKM = d; p.TravelMinutes = m;
                var pr = Preview.Places(inputs, picks: Pipeline.Picks(c), current: now, candidate: p);
                int g = pr.Changes.Count(x => x.KindValue == Preview.PlaceChange.Kind.Gained), l = pr.Changes.Count(x => x.KindValue == Preview.PlaceChange.Kind.Lost);
                Console.WriteLine(Fmt.F($"  {d,3:0} km / {m,3:0} min: located {pr.Located} (+{g} −{l}, {pr.Changes.Count - g - l} moved)   {Clock.Now() - t:0.00}s"));
            }
            return 0;
        }
        // `backtest [catalog]` hides the zone on days that have one and re-derives it.
        if (args.Count > 1 && args[1] == "backtest")
        {
            var url = args.Count > 2 ? args[2] : Integration.AppCatalogPath();
            Console.WriteLine($"back-testing the ballot against {url}");
            if (args.Count > 3 && args[3] == "sweep") { Backtest.SweepDaylight(url); }
            else { Backtest.Report(Backtest.Run(url)); }
            return 0;
        }
        if (args.Count > 2 && args[1] == "sweep")
        {
            var lim = args.Count > 3 ? Fmt.ParseInt(args[3]) : null;
            Integration.RadiusSweep(folder: args[2], limit: lim);
            return 0;
        }

        var root = args.Count > 1 ? args[1] : null;

        Console.WriteLine("PhotoMerge engine tests");
        T.TestBKTree();
        T.TestCascade();
        T.TestRealFindings();
        T.TestVideo();
        T.TestResolver();
        T.TestBallot();
        T.TestCatalog();
        T.TestPipeline();
        T.TestDecisions();
        T.TestExport();
        T.TestPreview();
        T.TestPreviewOrder();
        T.TestIngest();
        T.TestNamesAndSidecars();
        T.TestInstants();
        T.TestTakeoutEndToEnd();
        T.TestCompanions();
        T.TestExifTool();
        T.TestAct();
        T.TestPlanList();
        T.TestSaveAgain();
        T.TestLocalDifference();
        T.TestAudit();
        T.TestManual();
        T.TestGuide();
        T.TestSnapshot();
        T.TestTidy();
        T.TestKeeper();
        T.TestVideoDates();
        T.TestMove();
        T.TestSaveRules();
        T.TestReview3();
        T.TestAreas();
        T.TestActRules();
        T.TestGazetteer();
        T.TestLang();
        T.TestReview4();
        if (root != null)
        {
            T.TestSniff(root);
            T.TestExtract(root);
        }
        else
        {
            Console.WriteLine("\n(pass a folder to also run the real-file tests)");
        }

        Console.WriteLine($"\n{T.Checks - T.Failures}/{T.Checks} passed");
        return T.Failures == 0 ? 0 : 1;
    }
}
