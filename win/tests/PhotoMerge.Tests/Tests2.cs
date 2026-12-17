using System.Text.Json;

namespace PhotoMerge.Tests;

// The second half of main.swift's tests (testCompanions … testDecisions), translated
// one for one: same check names, same data, same expected values.
public static partial class T
{
    // `try?` on a statement, and on an expression.
    private static void Quietly(Action a) { try { a(); } catch { } }
    private static R? OrNull<R>(Func<R> f) where R : class { try { return f(); } catch { return null; } }

    /// `defer { try? FileManager.default.removeItem(at: dir) }` — the catalog is closed
    /// first, because Windows will not delete a file that is still open.
    private static void Remove(string dir, Catalog? c = null)
    {
        Quietly(() => c?.Dispose());
        Quietly(() => Directory.Delete(dir, true));
    }

    private static void EqMap(string name, Dictionary<string, string> got, Dictionary<string, string> want)
    {
        string Show(Dictionary<string, string> m) =>
            "[" + string.Join(", ", m.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + ": " + kv.Value)) + "]";
        var same = got.Count == want.Count && got.All(kv => want.TryGetValue(kv.Key, out var v) && v == kv.Value);
        Check(name, same, $"got {Show(got)}, want {Show(want)}");
    }

    public static void TestCompanions()
    {
        Console.WriteLine("\nLive Photos and motion photos");
        Companions.Side St(int g, string[] ids, string[] paths) =>
            new Companions.Side { Group = g, ContentIDs = new HashSet<string>(ids), Stems = new HashSet<string>(paths.Select(Companions.Stem)) };
        Companions.Side Mv(int g, string[] ids, string[] paths, double d) =>
            new Companions.Side { Group = g, ContentIDs = new HashSet<string>(ids), Stems = new HashSet<string>(paths.Select(Companions.Stem)), Duration = d };
        string[] none = Array.Empty<string>();
        Eq("a Photos library's own naming shares a stem",
           Companions.Stem("/L/0/ABC.heic"), Companions.Stem("/L/0/ABC_3.mov"));
        Eq("so does a Google motion pair", Companions.Stem("/T/PXL_1.MP.jpg"), Companions.Stem("/T/PXL_1.MP"));

        var p = Companions.Pair(stills: new List<Companions.Side> { St(0, new[] { "X" }, new[] { "/a/IMG_1.HEIC" }) },
                                movies: new List<Companions.Side> { Mv(0, new[] { "X" }, new[] { "/b/totally_different.mov" }, 2.5) });
        Eq("the identifier decides, whatever the names", p.ContainsKey(0) ? p[0].Rule : null, "content identifier");

        // the §2.11 failure: a long unrelated video with the same name beside the real clip
        p = Companions.Pair(stills: new List<Companions.Side> { St(0, none, new[] { "/a/IMG_7.JPG" }) },
                            movies: new List<Companions.Side> { Mv(0, none, new[] { "/a/IMG_7.MOV" }, 36), Mv(1, none, new[] { "/a/IMG_7(1).MOV", "/a/IMG_7.mov" }, 2.8) });
        Eq("a name alone attaches only a short clip", p.ContainsKey(0) ? p[0].Movie : (int?)null, 1);
        p = Companions.Pair(stills: new List<Companions.Side> { St(0, none, new[] { "/a/IMG_8.JPG" }) },
                            movies: new List<Companions.Side> { Mv(0, none, new[] { "/a/IMG_8.MOV" }, 36) });
        Eq("a long video that shares a name is not a companion", !p.ContainsKey(0), true);

        p = Companions.Pair(stills: new List<Companions.Side> { St(0, none, new[] { "/a/IMG_9.JPG" }) },
                            movies: new List<Companions.Side> { Mv(0, new[] { "OTHER" }, new[] { "/a/IMG_9.MOV" }, 2) });
        Eq("a movie whose identifier names another still is not paired by name", !p.ContainsKey(0), true);

        p = Companions.Pair(stills: new List<Companions.Side> { St(0, new[] { "Y" }, new[] { "/a/P.HEIC" }) },
                            movies: new List<Companions.Side> { Mv(0, new[] { "Y" }, new[] { "/a/P.MOV" }, 2), Mv(1, new[] { "Y" }, new[] { "/b/P copy.MOV" }, 2) });
        Eq("a still keeps one companion", p.Count, 1);

        // in the pipeline: one asset, and the clip is not a duplicate
        var dir = TempDir("pm-live");
        var tmp = Paths.Join(dir, "c.sqlite");
        var c = OrNull(() => new Catalog(tmp));
        if (c == null) { Check("opens", false); return; }
        try
        {
            c.TryTransaction(() =>
            {
                c.Run("""
                    INSERT INTO source(id, path, added_at) VALUES(1,'/L',0);
                    INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256, width, height,
                                     captured_at, utc_offset, content_id, state)
                      VALUES(1,1,'/L/0/A.heic','0/A.heic',2000,0,'image','s1',100,100,'2021:05:01 10:00:00','+08:00','CID-1','extracted');
                    INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256, width, height,
                                     duration, frames, captured_at, content_id, state)
                      VALUES(2,1,'/L/0/A_3.mov','0/A_3.mov',3000,0,'video','s2',100,100,2.5,X'00','2021:05:01 10:00:00','CID-1','extracted');
                    """);
            });
            var rep = OrNull(() => Pipeline.Cluster(c, radius: 4));
            if (rep == null) { Check("clusters", false); return; }
            Eq("a Live Photo is one photograph", rep.Assets, 1);
            Eq("and one Live Photo", rep.LivePhotos, 1);
            Eq("its clip is a companion", c.ScalarInt("SELECT COUNT(*) FROM member WHERE role='companion';"), 1);
            Eq("not a duplicate", c.ScalarInt("SELECT COUNT(*) FROM member WHERE role='duplicate';"), 0);
            Eq("so nothing is recoverable", c.ScalarInt("SELECT SUM(wasted) FROM cluster;"), 0);
            Eq("the still is kept", c.ScalarInt("SELECT file_id FROM member WHERE role='canonical';"), 1);
            Quietly(() => Pipeline.Resolve(c));
            var rec = Export.Records(c).FirstOrDefault();
            Eq("export names the clip as the companion", rec?.Companion, "/L/0/A_3.mov");
            EqSeq("and not as a duplicate", rec?.Duplicates, new List<string>());
            Eq("a Live Photo is not listed among duplicates", Decisions.List(c, Decisions.Filter.Duplicates).Total, 0);
            Eq("but is among Live Photos", Decisions.List(c, Decisions.Filter.Live).Total, 1);
            if (Decisions.Load(c, cluster: rec?.Asset ?? 0) is { } a)
            {
                Eq("and says so", Decisions.Identity(a).Answer, "A Live Photo");
            }
        }
        finally { Remove(dir, c); }
    }

    public static void TestExifTool()
    {
        Console.WriteLine("\nexiftool, the lossless writer");
        var et = OrNull(() => new ExifTool());
        if (et == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        var dir = TempDir("pm-et");
        try
        {
            Check("it starts, and reports a version", et.Version != null);
            Quietly(() => Directory.CreateDirectory(dir));
            var f = Paths.Join(dir, "with space & 'quote'.jpg");
            WriteJPEG(f, seed: 42, side: 256);
            var before = Extractor.Extract(f, isImage: true);
            try
            {
                et.Write(f, new Dictionary<string, string>
                {
                    ["EXIF:DateTimeOriginal"] = "2019:07:14 12:00:00", ["EXIF:OffsetTimeOriginal"] = "+08:00",
                    ["XMP-xmp:CreateDate"] = "2019:07:14 12:00:00+08:00",
                    ["IPTC:DateCreated"] = "2019:07:14", ["IPTC:TimeCreated"] = "12:00:00+08:00",
                    ["EXIF:GPSLatitude"] = "1.3", ["EXIF:GPSLatitudeRef"] = "N",
                    ["EXIF:GPSLongitude"] = "103.8", ["EXIF:GPSLongitudeRef"] = "E",
                });
                Check("writing reports success", true);
            }
            catch (Exception error) { Check("writing reports success", false, $"{error}"); }
            var back = OrNull(() => et.Read(f, new List<string> { "DateTimeOriginal", "OffsetTimeOriginal", "GPSLatitude", "XMP-xmp:CreateDate" }))
                       ?? new Dictionary<string, string>();
            Eq("the capture date reads back", back.GetValueOrDefault("ExifIFD:DateTimeOriginal"), "2019:07:14 12:00:00");
            Eq("so does its offset", back.GetValueOrDefault("ExifIFD:OffsetTimeOriginal"), "+08:00");
            Eq("and the place", Fmt.ParseDouble(back.GetValueOrDefault("GPS:GPSLatitude")) is { } la
                                    ? Math.Round(la * 10, MidpointRounding.AwayFromZero) / 10 : (double?)null, 1.3);
            var after = Extractor.Extract(f, isImage: true);
            Eq("the pixels are untouched", after?.PixelHash, before?.PixelHash);
            Check("while the bytes did change", after?.Sha256 != before?.Sha256);
            Eq("our own reader now sees the date", after?.CapturedAt, "2019:07:14 12:00:00");
            // a path that does not exist must fail loudly, not report success
            var failed = false;
            try { et.Write(Paths.Join(dir, "missing.jpg"), new Dictionary<string, string> { ["EXIF:Artist"] = "x" }); } catch { failed = true; }
            Check("a failed write is an error", failed);
        }
        finally
        {
            Quietly(() => ((object)et as IDisposable)?.Dispose());
            Remove(dir);
        }
    }

    public static void TestActRules()
    {
        Console.WriteLine("\nwhat a merged copy is called and carries");
        Eq("a RAW keeps its own extension", Act.OutputExtension("/x/shot.NEF", mime: "image/tiff"), "nef");
        Eq("as does a DNG", Act.OutputExtension("/x/shot.dng", mime: "image/tiff"), "dng");
        Eq("a TIFF with no extension gets one", Act.OutputExtension("/x/scan", mime: "image/tiff"), "tif");
        Eq("an HEIC named .jpg is written as .heic", Act.OutputExtension("/x/IMG.jpg", mime: "image/heic"), "heic");
        Eq("an AVIF keeps its name", Act.OutputExtension("/x/a.avif", mime: "image/heic"), "avif");
        var gif = Act.Tags(isVideo: false, local: "2020:05:01 12:00:00", offset: "+01:00", zoneSource: "tag", timeSource: "filename",
                           lat: 1.0, lon: 2.0, placeSource: "you entered it", fileHasGPS: false, options: new Act.Options(), mime: "image/gif");
        Check("a GIF gets no EXIF, which it cannot hold", gif.Keys.All(k => !k.StartsWith("EXIF:", StringComparison.Ordinal) && !k.StartsWith("IPTC:", StringComparison.Ordinal)));
        Eq("its date goes in XMP", gif.GetValueOrDefault("XMP-xmp:CreateDate"), "2020:05:01 12:00:00+01:00");
        Check("and its place too", gif.ContainsKey("XMP-exif:GPSLatitude"));
        var copied = Act.Tags(isVideo: false, local: "2020:05:01 12:00:00", offset: null, zoneSource: "none", timeSource: "mtime (unreliable)",
                              lat: 48.85, lon: 2.35, placeSource: "same day, same place", fileHasGPS: false, options: new Act.Options { WritePlaces = true });
        Check("a place worked out for a copy-dated file is never written", !copied.ContainsKey("EXIF:GPSLatitude"));
        Check("nor is its date", !copied.ContainsKey("EXIF:DateTimeOriginal"));
    }

    public static void TestAct()
    {
        Console.WriteLine("\nwriting a merged copy");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        var dir = TempDir("pm-act");
        string src = Paths.Join(dir, "src"), @out = Paths.Join(dir, "out");
        Quietly(() => Directory.CreateDirectory(src));
        Catalog? c = null;
        try
        {
            var t = (int)Resolver.Epoch("2019:07:14 04:00:00", "+00:00")!.Value;       // 12:00 at +08:00
            void Sidecar(string media, int ts, double? lat = null, double? lon = null)
            {
                var o = new Dictionary<string, object> { ["photoTakenTime"] = new Dictionary<string, object> { ["timestamp"] = ts.ToString() } };
                if (lat is { } la && lon is { } lo) o["geoDataExif"] = new Dictionary<string, object> { ["latitude"] = la, ["longitude"] = lo };
                Quietly(() => File.WriteAllBytes(Paths.Join(src, media + ".supplemental-metadata.json"), JsonSerializer.SerializeToUtf8Bytes(o)));
            }
            WriteJPEG(Paths.Join(src, "A.jpg"), seed: 1, side: 200, exifDate: "2019:07:14 12:00:00");
            Sidecar("A.jpg", t, lat: 1.29, lon: 103.85);
            Quietly(() => File.Copy(Paths.Join(src, "A.jpg"), Paths.Join(src, "A copy.jpg")));
            WriteJPEG(Paths.Join(src, "B.jpg"), seed: 2, side: 200);            // no date inside
            Sidecar("B.jpg", t + 60, lat: 1.30, lon: 103.84);
            WriteJPEG(Paths.Join(src, "C.jpg"), seed: 3, side: 200);            // nothing at all
            Dictionary<string, string> Shas(string d)
            {
                var m = new Dictionary<string, string>();
                string[] names;
                try { names = Directory.GetFileSystemEntries(d).Select(Paths.FileName).ToArray(); } catch { names = Array.Empty<string>(); }
                foreach (var f in names)
                {
                    var path = Paths.Join(d, f);
                    if (!File.Exists(path)) continue;
                    try { m[f] = Extractor.Sha(File.ReadAllBytes(path)); } catch { }
                }
                return m;
            }
            var before = Shas(src);

            c = OrNull(() => new Catalog(Paths.Join(dir, "c.sqlite")));
            if (c == null) { Check("opens", false); return; }
            c.TryTransaction(() =>
            {
                using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,0);");
                st.Bind(1, src).Done();
            });
            Ingest.Scan(c); Ingest.Extract(c, workers: 2);
            Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));

            // refusals first
            var refused = false;
            try { Act.Run(c, root: Paths.Join(src, "inside"), workers: 1); } catch { refused = true; }
            Check("a destination inside a source is refused", refused);

            var r = OrNull(() => Act.Run(c, root: @out, workers: 2));
            if (r == null) { Check("runs", false); return; }
            Eq("one file per photograph — the duplicate is not written", r.Written, 3);
            EqSeq("nothing failed", r.Failures.Select(x => x.Item2), new List<string>());
            var a = Paths.Join(@out, "2019", "07", "20190714_120000.jpg");
            var b = Paths.Join(@out, "2019", "07", "20190714_120100.jpg");
            var undated = Paths.Join(@out, "Undated", "C.jpg");
            foreach (var f in new[] { a, b, undated }) Check($"written: {Paths.Slashed(f[(@out.Length + 1)..])}", File.Exists(f));
            var fb = Extractor.Extract(b, isImage: true);
            Eq("B now carries the date it only had in its sidecar", fb?.CapturedAt, "2019:07:14 12:01:00");
            Eq("and its offset", fb?.UtcOffset, "+08:00");
            Eq("and its place", fb?.Lat is { } fbLat ? Math.Round(fbLat * 100, MidpointRounding.AwayFromZero) / 100 : (double?)null, 1.3);
            var fa = Extractor.Extract(a, isImage: true);
            Eq("A gains the offset worked out from its clock and sidecar", fa?.UtcOffset, "+08:00");
            double? mt = null;
            try { if (File.Exists(a)) mt = Clock.Epoch(File.GetLastWriteTimeUtc(a)); } catch { }
            Eq("the file date is the capture instant", mt is { } m0 ? (int)m0 : (int?)null, t);
            EqMap("the originals are byte-for-byte untouched", Shas(src), before);
            Eq("every row verified", c.ScalarInt("SELECT COUNT(*) FROM output WHERE state='verified' AND verified_at IS NOT NULL;"), 3);

            var again = OrNull(() => Act.Run(c, root: @out, workers: 2));
            if (again == null) { Check("reruns", false); return; }
            Eq("running again writes nothing", again.Written, 0);
            Eq("and knows what is done", again.AlreadyDone, 3);

            // the copy kept changes (as a keeper choice does): the old file goes, no `_2` appears
            // (the stored path is native, so the separator before the name is the platform's)
            var aCluster = c.ScalarInt($"SELECT m.cluster_id FROM member m JOIN file f ON f.id = m.file_id WHERE f.path LIKE '%{Paths.Sep}A.jpg';");
            c.TryTransaction(() => c.Run($"UPDATE member SET role = CASE role WHEN 'canonical' THEN 'duplicate' ELSE 'canonical' END WHERE cluster_id = {aCluster};"));
            var swapped = OrNull(() => Act.Run(c, root: @out, workers: 2));
            Eq("the new keeper is written", swapped?.Written, 1);
            List<string> written;
            try
            {
                written = Directory.EnumerateFileSystemEntries(@out, "*", SearchOption.AllDirectories)
                    .Select(x => Paths.Slashed(x[(@out.Length + 1)..]))
                    .Where(x => !x.EndsWith('/') && !x.Contains(".DS_Store") && x.Contains('.')).ToList();
            }
            catch { written = new List<string>(); }
            Eq("and the library still holds one file per photograph", written.Count, 3);
            Check("with no _2 beside the old one", !written.Any(x => x.Contains("_2.")));
            Eq("the manifest agrees", c.ScalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 3);
            c.TryTransaction(() => c.Run($"UPDATE member SET role = CASE role WHEN 'canonical' THEN 'duplicate' ELSE 'canonical' END WHERE cluster_id = {aCluster};"));
            Quietly(() => Act.Run(c, root: @out, workers: 2));

            // a crash mid-file leaves only a partial, which the next run replaces
            Quietly(() => File.WriteAllText(Act.PartialPath(undated), "half"));
            c.TryTransaction(() => c.Run("UPDATE output SET state='planned' WHERE target LIKE 'Undated/%';"));
            Quietly(() => File.Delete(undated));
            Quietly(() => Act.Run(c, root: @out, workers: 1));
            Check("a crash leftover is replaced", !File.Exists(Act.PartialPath(undated))
                                                && File.Exists(undated));

            // a crash after a file was moved into place, before it was recorded: known by its hash
            c.TryTransaction(() => c.Run("UPDATE output SET state='committing' WHERE target LIKE 'Undated/%';"));
            Quietly(() => File.WriteAllText(Act.PartialPath(a), "stray"));
            var resumed = OrNull(() => Act.Run(c, root: @out, workers: 1));
            Eq("a file moved in just before a crash is not written twice", resumed?.Written, 0);
            Check("nor left beside itself as _2", !File.Exists(Paths.Join(@out, "Undated", "C_2.jpg")));
            Eq("it is verified from what is on disk", c.ScalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 3);
            Check("and any half-written file is swept", !File.Exists(Act.PartialPath(a)));

            // undo spares a file changed since it was written
            Quietly(() => File.WriteAllText(b, "edited by hand"));
            var u = Act.Undo(c, root: @out);
            Eq("undo removes what is still as written", u.Removed, 2);
            Eq("and leaves a file changed since", u.KeptChanged, 1);
            Check("so that file is still there", File.Exists(b));
            Check("an emptied folder is tidied", !Directory.Exists(Paths.Join(@out, "Undated")) && !File.Exists(Paths.Join(@out, "Undated")));
            EqMap("the originals are still untouched", Shas(src), before);
        }
        finally { Remove(dir, c); }
    }

    public static void TestAudit()
    {
        Console.WriteLine("\nthe zone audit");
        Resolver.Resolved R(int id, string t, string off, double la, double lo, string zone = "tag")
        {
            var x = new Resolver.Resolved { ClusterID = id, LocalTime = t, TimeSource = "exif", UtcOffset = off, ZoneSource = zone,
                                            Lat = la, Lon = lo, PlaceSource = "measured" };
            x.Instant = Resolver.Epoch(t, off); return x;
        }
        // consistent: nothing to report
        var ok = new List<Resolver.Resolved> { R(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85), R(2, "2019:07:14 12:10:00", "+08:00", 1.29, 103.85) };
        Eq("a consistent day raises nothing", Audit.Zones(ok).Count, 0);
        // 10 minutes and 1 km apart, 3 hours apart in zone; the inferred one is blamed
        var bad = new List<Resolver.Resolved> { R(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85),
                                                R(2, "2019:07:14 09:10:00", "+05:00", 1.30, 103.86, zone: "nearest dated photo") };
        var f = Audit.Zones(bad);
        Eq("same place, same half hour, two zones", f.FirstOrDefault()?.KindValue, Audit.Finding.Kind.SamePlaceTwoZones);
        Eq("the worked-out one is blamed", f.FirstOrDefault()?.ClusterID, 2);
        // both read from their files: the neighbours decide, whichever was taken first
        var odd = new List<Resolver.Resolved> { R(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85), R(2, "2019:07:14 12:10:00", "+08:00", 1.29, 103.85),
                                                R(3, "2019:07:14 12:20:00", "+08:00", 1.29, 103.85), R(4, "2019:07:13 20:25:00", "-08:00", 1.29, 103.85) };
        EqSeq("the odd one out is blamed, not the first taken", Audit.Zones(odd).Select(x => x.ClusterID), new List<int> { 4 });
        Eq("with the offset its neighbours share", Audit.Zones(odd).FirstOrDefault()?.Expected, "+08:00");
        // far from any town (mid-Pacific), an even split cannot be settled
        var even = new List<Resolver.Resolved> { R(1, "2019:07:14 12:00:00", "-10:00", 5.0, -160.0), R(2, "2019:07:14 13:10:00", "-09:00", 5.0, -160.0) };
        EqSet("an even split puts both to the person", Audit.Zones(even).Select(x => x.ClusterID), new HashSet<int> { 1, 2 });
        // a whole session on home time outnumbers the one right photo; the town's clock settles it
        var session = Enumerable.Range(0, 5).Select(i => R(i, $"2019:07:13 20:0{i}:00", "-08:00", 1.29, 103.85)).ToList();
        session.Add(R(9, "2019:07:14 12:03:00", "+08:00", 1.29, 103.85));
        var sf = Audit.Zones(session);
        Check("the town's clock outweighs a wrong majority", !sf.Any(x => x.ClusterID == 9));
        EqSet("every photo on home time is flagged", sf.Select(x => x.ClusterID), new HashSet<int>(Enumerable.Range(0, 5)));
        Eq("the clock check alone flags a lone wrong zone", Audit.Zones(new List<Resolver.Resolved> { R(1, "2019:01:10 04:00:00", "-08:00", 1.29, 103.85) }).FirstOrDefault()?.KindValue, Audit.Finding.Kind.PlaceClock);
        Eq("with the offset clocks there showed", Audit.Zones(new List<Resolver.Resolved> { R(1, "2019:01:10 04:00:00", "-08:00", 1.29, 103.85) }).FirstOrDefault()?.Expected, "+08:00");
        Eq("daylight saving is the town's, not a guess", Audit.Zones(new List<Resolver.Resolved> { R(1, "2019:07:10 12:00:00", "+01:00", 38.7251, -9.1498),
                                                                                                   R(2, "2019:01:10 12:00:00", "+00:00", 38.7251, -9.1498) }).Count, 0);
        Eq("a zone the person set is left alone", Audit.Zones(new List<Resolver.Resolved> { R(1, "2019:01:10 04:00:00", "-08:00", 1.29, 103.85, zone: "you corrected it") }).Count, 0);
        // a flight: far apart, so different zones are fine
        var flight = new List<Resolver.Resolved> { R(1, "2019:07:14 12:00:00", "+08:00", 1.29, 103.85), R(2, "2019:07:14 06:20:00", "+02:00", 48.86, 2.35) };
        Eq("far apart, different zones are no contradiction", Audit.Zones(flight).Count, 0);
        // the place disputes, where no town is near: three tagged neighbours agree, one inferred differs
        var many = Enumerable.Range(0, 3).Select(i => R(i, $"2019:07:1{i} 12:00:00", "+08:00", 5.0, -160.0)).ToList();
        many.Add(R(9, "2019:07:20 12:00:00", "+09:00", 5.01, -160.01, zone: "nearest dated photo"));
        Eq("an offset the place disputes is flagged", Audit.Zones(many).FirstOrDefault(x => x.ClusterID == 9)?.KindValue, Audit.Finding.Kind.PlaceDisagrees);
        Eq("with what the place records", Audit.Zones(many).FirstOrDefault()?.Expected, "+08:00");

        // correcting keeps the instant and moves the clock
        var wrong = Input(1, Claim("2018:03:10 01:15:30", off: "-08:00", lat: 1.2903, lon: 103.8520));
        var (@fixed, st) = Resolver.Resolve(new List<Resolver.Input> { wrong }, fixes: new Dictionary<int, Resolver.Fix> { [1] = new Resolver.Fix { Offset = "+08:00" } });
        Eq("a correction moves the wall clock", @fixed[0].LocalTime, "2018:03:10 17:15:30");
        Eq("and keeps the instant", @fixed[0].Instant, Resolver.Epoch("2018:03:10 01:15:30", "-08:00"));
        Eq("and says who corrected it", @fixed[0].ZoneSource, "you corrected it");
        Eq("counted", st.ZoneCorrected, 1);
        var tags = Act.Tags(isVideo: false, local: @fixed[0].LocalTime, offset: @fixed[0].UtcOffset,
                            zoneSource: @fixed[0].ZoneSource, timeSource: @fixed[0].TimeSource, lat: null, lon: null,
                            placeSource: "measured", fileHasGPS: true, options: new Act.Options());
        Eq("the merged copy writes the corrected clock", tags.GetValueOrDefault("EXIF:DateTimeOriginal"), "2018:03:10 17:15:30");
        // or the clock was right and only the zone was wrong: the clock stays, the moment moves
        var kept = Resolver.Resolve(new List<Resolver.Input> { wrong }, fixes: new Dictionary<int, Resolver.Fix> { [1] = new Resolver.Fix { Offset = "+08:00", KeepClock = true } }).Out[0];
        Eq("keeping the clock leaves the wall time", kept.LocalTime, "2018:03:10 01:15:30");
        Eq("and moves the instant to that clock in the new zone", kept.Instant, Resolver.Epoch("2018:03:10 01:15:30", "+08:00"));
        Eq("under the corrected offset", kept.UtcOffset, "+08:00");
        Eq("and the corrected offset", tags.GetValueOrDefault("EXIF:OffsetTimeOriginal"), "+08:00");
    }

    public static void TestManual()
    {
        Console.WriteLine("\nfilled in by hand");
        bool Near((double Lat, double Lon)? a, double la, double lo)
        {
            if (a is not { } v) return false; return Math.Abs(v.Lat - la) < 1e-4 && Math.Abs(v.Lon - lo) < 1e-4;
        }
        Check("decimal pair", Near(Manual.Coordinate("38.7251, -9.1498"), 38.7251, -9.1498));
        Check("space separated", Near(Manual.Coordinate("38.7251 -9.1498"), 38.7251, -9.1498));
        Check("hemispheres", Near(Manual.Coordinate("33.87S 151.21E"), -33.87, 151.21));
        Check("west is negative", Near(Manual.Coordinate("40.7128 N, 74.0060 W"), 40.7128, -74.006));
        Check("degrees, minutes, seconds", Near(Manual.Coordinate("38°43'30\"N 9°8'59\"W"), 38.725, -9.149722));
        Check("longitude first, when the letters say so", Near(Manual.Coordinate("9.1498W, 38.7251N"), 38.7251, -9.1498));
        Check("negative decimals", Near(Manual.Coordinate("-33.87, 151.21"), -33.87, 151.21));
        Check("a west longitude written first keeps its sign", Near(Manual.Coordinate("74.0060W 40.7128N"), 40.7128, -74.006));
        Eq("out of range is refused", Manual.Coordinate("95, 10") == null, true);
        Eq("(0, 0) is refused", Manual.Coordinate("0, 0") == null, true);
        Eq("rubbish is refused", Manual.Coordinate("Lisbon") == null, true);

        // selection, as in Finder
        var order = new List<int> { 10, 11, 12, 13, 14 };
        var sel = Manual.Click(new HashSet<int>(), anchor: null, order: order, id: 11, command: false, shift: false);
        EqSet("a click selects one", sel.Selected, new HashSet<int> { 11 });
        sel = Manual.Click(sel.Selected, anchor: sel.Anchor, order: order, id: 13, command: false, shift: true);
        EqSet("⇧-click selects the range", sel.Selected, new HashSet<int> { 11, 12, 13 });
        sel = Manual.Click(sel.Selected, anchor: sel.Anchor, order: order, id: 12, command: true, shift: false);
        EqSet("⌘-click toggles one off", sel.Selected, new HashSet<int> { 11, 13 });
        sel = Manual.Click(sel.Selected, anchor: sel.Anchor, order: order, id: 14, command: true, shift: true);
        EqSet("⌘⇧-click adds a range", sel.Selected, new HashSet<int> { 11, 12, 13, 14 });
        sel = Manual.Click(sel.Selected, anchor: sel.Anchor, order: order, id: 10, command: false, shift: false);
        EqSet("a plain click starts over", sel.Selected, new HashSet<int> { 10 });

        // precedence: an entry fills gaps and guesses, never evidence
        var noDate = Input(1, Claim(null, mtime: 1_700_000_000));
        var exif = Input(2, Claim("2019:05:05 10:00:00", off: "+08:00", lat: 1, lon: 1));
        var inferredPlace = Input(3, Claim("2019:05:05 11:00:00", off: "+08:00"));   // takes #2's place by same-day
        var m = new Dictionary<int, Manual.Entry>
        {
            [1] = new Manual.Entry { Day = "2018:03:04", Lat = 1.29, Lon = 103.85 },
            [2] = new Manual.Entry { Day = "2000:01:01", Lat = 5, Lon = 5 },
            [3] = new Manual.Entry { Day = null, Lat = 31.2, Lon = 121.5 },
        };
        var (r, st) = Resolver.Resolve(new List<Resolver.Input> { noDate, exif, inferredPlace }, manual: m);
        Resolver.Resolved one = r.First(x => x.ClusterID == 1), two = r.First(x => x.ClusterID == 2), three = r.First(x => x.ClusterID == 3);
        Eq("an entered day replaces a file date", one.LocalTime, "2018:03:04 12:00:00");
        Eq("and says whose it is", one.TimeSource, "you entered the day");
        Eq("an entered place fills a gap", one.PlaceSource, "you entered it");
        Eq("an entry never overrules EXIF", two.LocalTime, "2019:05:05 10:00:00");
        Eq("or measured GPS", two.PlaceSource, "measured");
        Eq("but replaces a worked-out place", three.Lat, 31.2);
        EqSeq("counted", new List<int> { st.TimeEntered, st.PlaceEntered }, new List<int> { 1, 2 });

        // stored by content hash, through the real catalog
        var dir = TempDir("pm-man");
        var tmp = Paths.Join(dir, "c.sqlite");
        var c = OrNull(() => new Catalog(tmp));
        if (c == null) { Check("opens", false); return; }
        try
        {
            c.TryTransaction(() => c.Run("""
                INSERT INTO source(id, path, added_at) VALUES(1,'/x',0);
                INSERT INTO file(id, source_id, path, rel_path, size, mtime, kind, sha256, width, height, state)
                  VALUES(1,1,'/x/a.jpg','a.jpg',10,1700000000,'image','sa',10,10,'extracted'),
                        (2,1,'/x/b.jpg','b.jpg',10,1700000000,'image','sb',10,10,'extracted');
                """));
            Quietly(() => Pipeline.Cluster(c, radius: 0)); Quietly(() => Pipeline.Resolve(c));
            var ids = Manual.Rows(c, Manual.Filter.Either).Select(x => x.Id).ToList();
            Eq("both appear as needing a date and place", ids.Count, 2);
            Manual.Set(c, clusters: ids, day: "2015:08:01");
            Manual.Set(c, clusters: new List<int> { ids[0] }, lat: 40.0, lon: 116.0);
            Quietly(() => Pipeline.Resolve(c));
            Eq("the batch got its day", Manual.Rows(c, Manual.Filter.Date).Count, 0);
            Eq("one still lacks a place", Manual.Rows(c, Manual.Filter.Place).Count, 1);
            Eq("both are listed as filled in", Manual.Rows(c, Manual.Filter.Entered).Count, 2);
            // accepting a worked-out place: a fact of its own, read as chosen, not typed
            Manual.Confirm(c, places: new List<(int Cluster, double Lat, double Lon)> { (ids[1], 38.7, -9.1) });
            var accepted = Manual.Load(c).GetValueOrDefault(ids[1]);
            Eq("an accepted place is stored as confirmed", accepted?.Confirmed, true);
            Eq("and listed among what you settled", Manual.Rows(c, Manual.Filter.Entered).Count, 2);
            Manual.Set(c, clusters: new List<int> { ids[1] }, lat: 40.0, lon: 116.0);
            Eq("typing a place over it makes it an entry again", Manual.Load(c).GetValueOrDefault(ids[1])?.Confirmed, false);
            Manual.Set(c, clusters: ids, clearDay: true, clearPlace: true);
            Quietly(() => Pipeline.Resolve(c));
            Eq("clearing restores the gap", Manual.Rows(c, Manual.Filter.Date).Count, 2);
            Eq("and leaves nothing stored", c.ScalarInt("SELECT COUNT(*) FROM manual_fact;"), 0);
            // what a merged copy would write for an entered day
            var t = Act.Tags(isVideo: false, local: "2015:08:01 12:00:00", offset: null, zoneSource: "none",
                             timeSource: "you entered the day", lat: 40, lon: 116, placeSource: "you entered it",
                             fileHasGPS: false, options: new Act.Options());
            Eq("the entered day is written, at noon", t.GetValueOrDefault("EXIF:DateTimeOriginal"), "2015:08:01 12:00:00");
            Eq("and the entered place", t.GetValueOrDefault("EXIF:GPSLatitude"), "40.0000000");
        }
        finally { Remove(dir, c); }
    }

    public static void TestSnapshot()
    {
        Console.WriteLine("\nundo: one snapshot for every choice");
        var dir = TempDir("pm-undo");
        var tmp = Paths.Join(dir, "c.sqlite");
        var c = OrNull(() => new Catalog(tmp));
        if (c == null) { Check("opens", false); return; }
        try
        {
            c.TryTransaction(() => c.Run("""
                INSERT INTO source(id, path, added_at, exclude) VALUES(1, '/x', 0, 'Screenshots');
                INSERT INTO zone_pick VALUES(18000, '+08:00', 1);
                INSERT INTO pair_decision VALUES('a', 'b', 1, 1);
                INSERT INTO keeper VALUES('k', 1);
                INSERT INTO zone_fix(sha, utc_offset, chosen_at) VALUES('z', '+08:00', 1);
                INSERT INTO manual_fact(sha, day, lat, lon, set_at) VALUES('m', '2015:08:01', 1.29, 103.85, 1);
                INSERT INTO place_rule(folder, lat, lon, label, created) VALUES('Trip', 1.5, 2.5, 'it''s here', 1);
                INSERT INTO setting VALUES('radius', '4');
                """));
            string State()
            {
                return string.Join("\n", new[] { "zone_pick", "pair_decision", "keeper", "zone_fix", "manual_fact", "place_rule", "setting" }.Select(t =>
                {
                    var rows = new List<string>();
                    if (c.TryPrepare($"SELECT * FROM {t} ORDER BY 1;") is { } st)
                    {
                        while (st.Step()) rows.Add(string.Join("|", Enumerable.Range(0, 8).Select(i => st.Text(i) ?? "∅")));
                        st.Close();
                    }
                    return t + ":" + string.Join(";", rows);
                })) + "\nexclude:" + (c.Setting("x") ?? "") + c.ScalarInt("SELECT length(exclude) FROM source;").ToString();
            }
            var before = State();
            var snap = OrNull(() => Snapshot.Take(c));
            if (snap == null) { Check("a snapshot can be taken", false); return; }
            c.TryTransaction(() => c.Run("""
                DELETE FROM zone_pick; UPDATE keeper SET sha='changed'; DELETE FROM manual_fact;
                INSERT INTO place_rule(folder, lat, lon, label, created) VALUES('Other', 0, 0, 'x', 2);
                UPDATE setting SET value='8'; UPDATE source SET exclude = NULL;
                """));
            Check("the change took", State() != before);
            snap.Apply(c);
            Eq("restoring the snapshot restores every choice exactly", State(), before);
            Eq("quotes in a value survive", c.ScalarInt("SELECT COUNT(*) FROM place_rule WHERE label = 'it''s here';"), 1);
            Eq("and the source's exclusions", c.ScalarInt("SELECT COUNT(*) FROM source WHERE exclude = 'Screenshots';"), 1);
        }
        finally { Remove(dir, c); }
    }

    public static void TestTidy()
    {
        Console.WriteLine("\ntidy in place");
        var dir = TempDir("pm-tidy");
        string src = Paths.Join(dir, "src"), fakeTrash = Paths.Join(dir, "trash");
        var lib = Paths.Join(dir, "My.photoslibrary", "originals");
        foreach (var d in new[] { src, fakeTrash, lib }) Quietly(() => Directory.CreateDirectory(d));
        Catalog? c = null;
        try
        {
            WriteJPEG(Paths.Join(src, "a.jpg"), seed: 1);
            Quietly(() => File.Copy(Paths.Join(src, "a.jpg"), Paths.Join(src, "a copy.jpg")));
            Quietly(() => File.Copy(Paths.Join(src, "a.jpg"), Paths.Join(src, "a copy 2.jpg")));
            WriteJPEG(Paths.Join(lib, "L.jpg"), seed: 2);
            Quietly(() => File.Copy(Paths.Join(lib, "L.jpg"), Paths.Join(lib, "L2.jpg")));
            c = OrNull(() => new Catalog(Paths.Join(dir, "c.sqlite")));
            if (c == null) { Check("opens", false); return; }
            c.TryTransaction(() => c.Run($"INSERT INTO source(path, added_at) VALUES('{src}',0),('{lib}',0);"));
            Ingest.Scan(c); Ingest.Extract(c, workers: 2); Quietly(() => Pipeline.Cluster(c, radius: 4));
            var plan = Tidy.PlanValue(c);
            Eq("two extra copies to tidy", plan.Candidates.Count, 2);
            Eq("nothing inside a Photos library is touched", plan.InPhotosLibrary, 1);
            var trashed = new List<string>();
            Func<string, string> mover = u =>
            {
                var d = Paths.Join(fakeTrash, Paths.FileName(u));
                File.Move(u, d); trashed.Add(d); return d;
            };
            // the last copy is never moved: change the kept one first and nothing may go
            var kept = c.ScalarInt("SELECT COUNT(*) FROM file;");
            // (the stored path is native, so the separators around `src` are the platform's)
            string KeptPath()
            {
                if (c.TryPrepare($"SELECT f.path FROM member m JOIN file f ON f.id=m.file_id WHERE m.role='canonical' AND f.path LIKE '%{Paths.Sep}src{Paths.Sep}%';") is not { } st) return "";
                try { return st.Step() ? (st.Text(0) ?? "") : ""; } finally { st.Close(); }
            }
            var keptPath = KeptPath();
            byte[]? original = null;
            try { original = File.ReadAllBytes(keptPath); } catch { }
            Quietly(() => File.WriteAllText(keptPath, "changed"));
            var r = Tidy.Run(c, trash: mover);
            Eq("with its kept copy changed, nothing is trashed", r.Moved, 0);
            Quietly(() => { if (original != null) File.WriteAllBytes(keptPath, original); });
            r = Tidy.Run(c, trash: mover);
            Eq("the extra copies go to the Trash", r.Moved, 2);
            Check("and the kept copy stays", File.Exists(keptPath));
            Eq("each move is recorded", c.ScalarInt("SELECT COUNT(*) FROM trashed;"), 2);
            Eq("tidying again finds nothing more", Tidy.PlanValue(c).Candidates.Count, 0);
            // a crash after a move, before it was recorded: the row waits with no Trash location
            c.TryTransaction(() => c.Run("UPDATE trashed SET trash_path = '' WHERE file_id = (SELECT MIN(file_id) FROM trashed);"));
            var back = Tidy.Restore(c, trashFolder: _ => fakeTrash);
            Eq("restore puts them back, one found in the Trash by its hash", back.Restored, 2);
            int? count = null;
            try { count = Directory.GetFileSystemEntries(src).Length; } catch { }
            Eq("where they were", count, 3);
            // a crash before the move: the row is dropped, the file never left
            c.TryTransaction(() => c.Run("INSERT INTO trashed(file_id, sha, original, trash_path, at) SELECT id, sha256, path, '', 0 FROM file WHERE path LIKE '%a copy.jpg';"));
            Tidy.Reconcile(c, trashFolder: _ => fakeTrash);
            Eq("a move that never happened is forgotten", c.ScalarInt("SELECT COUNT(*) FROM trashed;"), 0);
            _ = kept;
        }
        finally { Remove(dir, c); }
    }

    public static void TestAreas()
    {
        Console.WriteLine("\nworked-out places, by area");
        Manual.Row Row(int id, double la, double lo, string t = "2019:07:14 12:00:00") =>
            new Manual.Row { Id = id, Path = "", LocalTime = t, TimeSource = "exif", PlaceSource = "same day, same place", Lat = la, Lon = lo };
        var rows = new List<Manual.Row> { Row(1, 40.71, -74.00), Row(2, 40.75, -73.98), Row(3, 38.72, -9.15), Row(4, 40.80, -73.95), Row(5, 38.80, -9.20),
                                          Row(6, 35.68, 139.69), new Manual.Row { Id = 7, Path = "", LocalTime = null, TimeSource = "none", PlaceSource = "none" } };
        var g = Manual.Areas(rows);
        EqSeq("three areas, largest first", g.Select(x => x.Count), new List<int> { 3, 2, 1 });
        EqSet("New York's photographs together", g[0].Select(x => x.Id), new HashSet<int> { 1, 2, 4 });
        Eq("a photograph without a place joins no area", g.SelectMany(x => x).Count(), 6);
        Check("a worked-out place is one to look at", Row(1, 0, 0).WorkedOut);
        Check("an accepted one is not", !new Manual.Row { Id = 8, Path = "", LocalTime = null, TimeSource = "exif", PlaceSource = "you confirmed it" }.WorkedOut);
        Check("and reads as chosen, not inferred", !Format.IsInferred("you confirmed it"));
    }

    public static void TestGazetteer()
    {
        Console.WriteLine("\nplace names, offline");
        Check("the places file is found and loaded", Gazetteer.Places.Count > 30_000);
        Eq("Lisbon reads as Lisbon", Gazetteer.Describe(38.7251, -9.1498), "Lisbon, Portugal");
        Eq("Singapore by its coordinates", Gazetteer.Describe(1.29, 103.85), "Singapore");
        Eq("a little way out says near", Gazetteer.Describe(65.68, -17.30), "near Akureyri, Iceland");
        Eq("deep wilderness keeps its coordinates rather than a far town's name", Gazetteer.Describe(44.6, -110.5), null);
        Eq("mid-ocean has no name", Gazetteer.Describe(0.0, -140.0), null);
        Eq("a name finds the city", Gazetteer.Search("Lisbon").FirstOrDefault()?.Country, "Portugal");
        Eq("so does a Japanese one", Gazetteer.Search("東京").FirstOrDefault()?.Name, "Tokyo");
        Eq("and one typed without accents", Gazetteer.Search("sao paulo").FirstOrDefault()?.Name, "São Paulo");
        Eq("the most populous comes first", Gazetteer.Search("Springfield").FirstOrDefault()?.Region, "Missouri");
        Eq("one letter is not a search", Gazetteer.Search("B").Count, 0);
        // crossing the antimeridian: Fiji straddles ±180°
        Check("the date line is not a wall", Gazetteer.Nearest(-18.0, 179.99) != null);
    }

    public static void TestGuide()
    {
        Console.WriteLine("\nthe guided review");
        Eq("a clean collection needs nothing", Guide.Cards(new Guide.Inputs()).Count, 0);
        var i = new Guide.Inputs(); i.Duplicates = 6; i.WastedBytes = 20_000_000; i.WrongZones = 104; i.WrongZoneDays = 51;
        i.MissingEither = 955; i.MissingPlace = 955; i.EditedCopies = 1;
        var cs = Guide.Cards(i);
        Eq("wrong times come first — they are wrong data", cs.FirstOrDefault()?.KindValue, Guide.Card.Kind.WrongTime);
        Eq("in plain words", cs.FirstOrDefault()?.Title, "104 photos show the wrong time");
        Check("and say how many land on the wrong day", cs.FirstOrDefault()?.Detail.Contains("51 of them") == true);
        Eq("singular where it is one", cs.FirstOrDefault(x => x.KindValue == Guide.Card.Kind.Edited)?.Title, "1 edited copy");
        EqSeq("order", cs.Select(x => x.KindValue), new List<Guide.Card.Kind> { Guide.Card.Kind.WrongTime, Guide.Card.Kind.Duplicates, Guide.Card.Kind.Edited, Guide.Card.Kind.Missing });
        var j = i with { }; j.Duplicates = 7;
        Check("a new duplicate changes the card's signature",
              Guide.Cards(j).FirstOrDefault(x => x.KindValue == Guide.Card.Kind.Duplicates)?.Signature != cs.FirstOrDefault(x => x.KindValue == Guide.Card.Kind.Duplicates)?.Signature);
    }

    public static void TestExport()
    {
        Console.WriteLine("\nexport");
        Eq("a plain value is left alone", Export.Field("IMG_1.JPG"), "IMG_1.JPG");
        Eq("a comma is quoted", Export.Field("a,b.jpg"), "\"a,b.jpg\"");
        Eq("a quote is doubled", Export.Field("say \"cheese\".jpg"), "\"say \"\"cheese\"\".jpg\"");
        Eq("a newline is quoted", Export.Field("a\nb"), "\"a\nb\"");
        Eq("a formula in a path is defused", Export.Field("=HYPERLINK(1)", defuse: true), "\"'=HYPERLINK(1)\"");
        // found on real data: the guard once turned every western offset into '-07:00
        var west = new Export.Record { Asset = 1, Kept = "/a.jpg", Duplicates = new List<string>(), RecoverableBytes = 0,
                                       LocalTime = null, UtcOffset = "-07:00", InstantUTC = null,
                                       TimeSource = "exif", ZoneSource = "tag", Latitude = 37.7,
                                       Longitude = -122.4, PlaceSource = "measured" };
        var row = Export.Csv(new List<Export.Record> { west }).Split("\r\n")[1];
        Check("a negative offset survives export", row.Contains(",-07:00,"));
        Check("a western longitude survives export", row.Contains(",-122.400000,"));
        Eq("exif time becomes ISO", Export.IsoLocal("2021:03:07 14:22:31"), "2021-03-07T14:22:31");

        var rec = new Export.Record { Asset = 7, Kept = "/p/a,1.jpg", Duplicates = new List<string> { "/p/b.jpg", "/p/c.jpg" },
                                      RecoverableBytes = 10, LocalTime = "2021-03-07T14:22:31",
                                      UtcOffset = null, InstantUTC = null, TimeSource = "exif",
                                      ZoneSource = "none", Latitude = null, Longitude = null, PlaceSource = "none" };
        var lines = Export.Csv(new List<Export.Record> { rec }).Split("\r\n");
        Eq("header row first", lines.FirstOrDefault()?.StartsWith("asset,kept,duplicates", StringComparison.Ordinal), true);
        Check("duplicates share one quoted cell", lines[1].Contains("\"/p/b.jpg\n/p/c.jpg\""));
        Check("no zone means no instant, not a UTC guess", lines[1].Contains(",,,exif,none"));
        List<Export.Record>? back = null;
        try
        {
            var d = Export.Json(new List<Export.Record> { rec });
            // the keys are the Swift ones (camelCase); the properties here are PascalCase
            back = JsonSerializer.Deserialize<List<Export.Record>>(d, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { }
        if (back != null)
        {
            EqSeq("json round-trips", back, new List<Export.Record> { rec });
        }
        else { Check("json encodes", false); }
    }

    public static void TestDecisions()
    {
        Console.WriteLine("\nexplaining a decision");
        // `r with { }`: a Swift struct is copied when it is passed
        Decisions.Asset Asset(List<Decisions.FileClaim> files, Resolver.Resolved r, string method = "single") =>
            new Decisions.Asset { ClusterID = 1, Method = method, Files = files, Resolution = r with { } };
        Decisions.FileClaim File(int id, string? t, double? lat = null) =>
            new Decisions.FileClaim { Id = id, Path = $"/p/IMG_{id}.JPG", Role = id == 1 ? "canonical" : "duplicate",
                                      Reason = id == 1 ? "kept: 4032×3024, 3000 KB" : "duplicate", CapturedAt = t,
                                      UtcOffset = null, Lat = lat, Lon = lat, Model = null, Bytes = 1, Width = 1, Height = 1 };
        var r = new Resolver.Resolved { ClusterID = 1, LocalTime = "2019:07:04 18:30:00", TimeSource = "exif" };

        // copies that disagree about the date: say so, and say which won and why
        var t = Decisions.Time(Asset(new List<Decisions.FileClaim> { File(1, "2019:07:04 18:30:00"), File(2, "2020:01:02 09:00:00") }, r, method: "similar"));
        Check("disagreeing copies are named", t.Why.Contains("disagree") && t.Why.Contains("2 Jan 2020"));
        Check("and the rule is stated", t.Why.Contains("earliest"));

        r.TimeSource = "mtime (unreliable)";
        var m = Decisions.Time(Asset(new List<Decisions.FileClaim> { File(1, null) }, r));
        Eq("a file date is inferred", m.Provenance, Decisions.Provenance.Inferred);
        Check("and it warns what a file date usually is", m.Why.Contains("copied or exported"));

        r.ZoneSource = "nearest dated photo"; r.UtcOffset = "+02:00";
        var z = Decisions.Zone(Asset(new List<Decisions.FileClaim> { File(1, null) }, r));
        Eq("a borrowed zone is inferred", z.Provenance, Decisions.Provenance.Inferred);
        Check("and names the two-day window", z.Why.Contains("two days"));
        r.ZoneSource = "you chose it";
        Eq("a chosen zone is credited to the person", Decisions.Zone(Asset(new List<Decisions.FileClaim> { File(1, null) }, r)).Provenance, Decisions.Provenance.Chosen);

        r.Lat = 1; r.Lon = 2; r.PlaceSource = "nearest fix, 12 min";
        var @params = new Resolver.Params(); @params.TravelMinutes = 45;
        var p = Decisions.Place(Asset(new List<Decisions.FileClaim> { File(1, null) }, r), @params);
        Check("a borrowed place gives the gap and the bound it used",
              p.Why.Contains("12 min") && p.Why.Contains("45-minute"));
        r.PlaceSource = "same day, same place"; @params.DayRadiusKM = 10;
        Check("a same-day place gives the radius it used",
              Decisions.Place(Asset(new List<Decisions.FileClaim> { File(1, null) }, r), @params).Why.Contains("10 km"));
    }
}
