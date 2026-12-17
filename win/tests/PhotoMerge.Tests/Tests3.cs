using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ImageMagick;

namespace PhotoMerge.Tests;

// The tests main.swift gained after 1.0.2 (testRealFindings … testReview4), translated
// one for one: same check names, same data, same expected values.
public static partial class T
{
    // ---------------------------------------------------------------- helpers

    /// `FileManager.subpathsOfDirectory(atPath:)` filtered to files: every file under
    /// `d`, relative and with "/" between components, sorted.
    private static List<string> Subpaths(string d)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        try
        {
            return Directory.EnumerateFiles(d, "*", opts).Select(p => Paths.Slashed(Path.GetRelativePath(d, p)))
                            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
        catch { return new List<string>(); }
    }

    /// The photographs under a folder, as main.swift's `jpgs`.
    private static List<string> Jpgs(string d) => Subpaths(d).Where(p => p.EndsWith(".jpg", StringComparison.Ordinal)).ToList();

    /// A catalog in `dir` reading the one source `src`.
    private static Catalog? CatalogWithSource(string dir, string src)
    {
        var c = OrNull(() => new Catalog(Paths.Join(dir, "c.sqlite")));
        if (c == null) return null;
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,0);");
            st.Bind(1, src).Done();
        });
        return c;
    }

    /// scan, read, group, resolve — the app's own stages.
    private static void Analyse(Catalog c)
    {
        Ingest.Scan(c); Ingest.Extract(c, workers: 2);
        Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
    }

    /// A stored path ends in this name: `path LIKE '%/name'` with the platform's separator.
    private static string Under(string name) => $"%{Paths.Sep}{name}";

    private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// `chmod 0o000` (unreadable) / `0o555` (read-only) / `0o755` on a folder. On
    /// Windows a deny entry for the current user does the same, and is taken off again.
    private static void Lock(string dir, string how)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var mode = how switch
                {
                    "none" => UnixFileMode.None,
                    "read" => UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                              | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
                    _ => UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                         | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
                };
                File.SetUnixFileMode(dir, mode);
                return;
            }
            WindowsLock(dir, how);
        }
        catch { }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void WindowsLock(string dir, string how)
    {
        var di = new DirectoryInfo(dir);
        var acl = di.GetAccessControl();
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var all = System.Security.AccessControl.FileSystemRights.ListDirectory
                  | System.Security.AccessControl.FileSystemRights.CreateFiles
                  | System.Security.AccessControl.FileSystemRights.CreateDirectories
                  | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles;
        acl.RemoveAccessRuleAll(new System.Security.AccessControl.FileSystemAccessRule(me, all, System.Security.AccessControl.AccessControlType.Deny));
        var rights = how switch
        {
            "none" => System.Security.AccessControl.FileSystemRights.ListDirectory,
            "read" => System.Security.AccessControl.FileSystemRights.CreateFiles
                      | System.Security.AccessControl.FileSystemRights.CreateDirectories
                      | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            _ => (System.Security.AccessControl.FileSystemRights)0,
        };
        if (rights != 0)
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(me, rights, System.Security.AccessControl.AccessControlType.Deny));
        di.SetAccessControl(acl);
    }

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int UnixLink(string existing, string newPath);

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateHardLink(string newPath, string existing, IntPtr security);

    /// `FileManager.linkItem(at:to:)`: a second name for the same file.
    private static bool HardLink(string existing, string newPath)
    {
        try { return OperatingSystem.IsWindows() ? CreateHardLink(newPath, existing, IntPtr.Zero) : UnixLink(existing, newPath) == 0; }
        catch { return false; }
    }

    /// `FileManager.createSymbolicLink(at:withDestinationURL:)` to a folder. Windows
    /// allows it only with Developer Mode or as an administrator.
    private static bool SymLink(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); return true; }
        catch { return false; }
    }

    /// RGB pixels (top row first) into a picture file.
    private static void WritePixels(string path, byte[] px, int w, int h, MagickFormat format, int quality = 92,
                                    string? exifDate = null, string? note = null)
    {
        try
        {
            using var img = new MagickImage();
            img.ReadPixels(px, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.RGB));
            img.Format = format;
            img.Quality = (uint)quality;
            if (format == MagickFormat.Png) img.Settings.SetDefine(MagickFormat.Png, "exclude-chunk", "date,time");
            if (exifDate != null)
            {
                var exif = new ExifProfile();
                exif.SetValue(ExifTag.DateTimeOriginal, exifDate);
                img.SetProfile(exif);
            }
            if (note != null) img.SetAttribute("Description", note);
            img.Write(path);
        }
        catch { }
    }

    /// Fill a rectangle given in CoreGraphics' coordinates (y up from the bottom edge).
    private static void FillRect(byte[] px, int w, int h, double x, double y, double rw, double rh, byte r, byte g, byte b)
    {
        int x0 = Math.Clamp((int)Math.Round(x), 0, w), x1 = Math.Clamp((int)Math.Round(x + rw), 0, w);
        int y0 = Math.Clamp(h - (int)Math.Round(y + rh), 0, h), y1 = Math.Clamp(h - (int)Math.Round(y), 0, h);
        for (var yy = y0; yy < y1; yy++)
            for (var xx = x0; xx < x1; xx++)
            {
                var i = (yy * w + xx) * 3;
                px[i] = r; px[i + 1] = g; px[i + 2] = b;
            }
    }

    private static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    /// A scene with one thing in it that can be moved, saved at a chosen size and quality.
    ///
    /// The Swift harness draws with CoreGraphics and encodes with ImageIO; this paints
    /// the same shapes from the same generator and encodes with Magick.NET.
    public static void WriteScene(string path, int seed, int side, double quality, double subjectAt, string? exifDate = null)
    {
        var px = new byte[side * side * 3];
        var x = unchecked((ulong)((long)seed * 2654435761L + 7));
        double R() { x ^= x << 13; x ^= x >> 7; x ^= x << 17; return (double)(x % 1000) / 1000; }
        double s = side;
        for (var n = 0; n < 14; n++)
        {
            byte red = B(R()), green = B(R()), blue = B(R());
            double rx = R() * s, ry = R() * s, rw = R() * s * 0.6, rh = R() * s * 0.6;
            FillRect(px, side, side, rx, ry, rw, rh, red, green, blue);
        }
        // the subject: an ellipse of 0.12 × side at (subjectAt, 0.45), y up
        double d = 0.12 * s, cx = subjectAt * s + d / 2, cy = 0.45 * s + d / 2, rad = d / 2;
        for (var row = 0; row < side; row++)
        {
            var yc = s - (row + 0.5);
            for (var col = 0; col < side; col++)
            {
                double dx = col + 0.5 - cx, dy = yc - cy;
                if (dx * dx + dy * dy > rad * rad) continue;
                var i = (row * side + col) * 3;
                px[i] = B(0.95); px[i + 1] = B(0.2); px[i + 2] = B(0.1);
            }
        }
        WritePixels(path, px, side, side, MagickFormat.Jpeg, quality: (int)Math.Round(quality * 100), exifDate: exifDate);
    }

    /// Bytes in regular files under a folder.
    public static long BytesUnder(string dir)
    {
        long n = 0;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                if (f.LinkTarget != null || f.Name.StartsWith("c.sqlite", StringComparison.Ordinal)) continue;
                n += f.Length;
            }
        }
        catch { }
        return n;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    private static byte[] Repeat(byte v, int n) { var a = new byte[n]; Array.Fill(a, v); return a; }
    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    /// Swift's `LString("…")`, to read the key it builds.
    private static LString Ls(LString s) => s;

    // ---------------------------------------------------------------- found on real photographs

    public static void TestRealFindings()
    {
        Console.WriteLine("\nfound on real photographs");
        const string t = "2022:08:18 19:20:59";
        Clusterer.Item It(int id, ulong d, string? at = t, int bytes = 1000, string mime = "image/jpeg", bool camera = true) =>
            Item(id, dhash: d, bytes: bytes, capturedAt: at) with { Mime = mime, HasCamera = camera };
        Dictionary<Clusterer.PairKey, bool> Said(int a, int b, bool same) => new() { [new Clusterer.PairKey(a, b)] = same };
        // six bits apart: outside the dial of 4
        var r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0), It(2, 0b111111) }, radius: 4);
        EqSeq("same second, just past the dial: put to the person", r.Pairs.Select(p => p.OutcomeValue), new[] { Clusterer.Pair.Outcome.Variant });
        Eq("and never joined by the machine", r.Groups.Count, 2);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0, at: null), It(2, 0b111111, at: null) }, radius: 4);
        Eq("undated and past the dial: not compared, as before", r.Pairs.Count, 0);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0), It(2, 0b111111, at: "2022:08:18 19:21:00") }, radius: 4);
        Eq("a second apart and past the dial: not compared", r.Pairs.Count, 0);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0), It(2, 0x1ff) }, radius: 4);
        Eq("nine bits apart is too far even in the same second", r.Pairs.Count, 0);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0), It(2, 0b111111) }, radius: 4, decisions: Said(1, 2, true));
        Eq("said to be the same, they join", r.Groups.Count, 1);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0), It(2, 0b111111) }, radius: 0);
        Eq("with matching by likeness off, nothing is asked", r.Pairs.Count, 0);

        // which copy is kept
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0, bytes: 5000), It(2, 0, bytes: 3000, mime: "image/heic") }, radius: 4);
        Eq("the HEIC is kept over its larger JPEG conversion", r.Groups[0].Canonical, 1);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0, bytes: 5000, mime: "image/heic", camera: false), It(2, 0, bytes: 3000) }, radius: 4);
        Eq("the copy that names its camera is kept before format or size", r.Groups[0].Canonical, 1);
        r = Clusterer.Cluster(new List<Clusterer.Item> { It(1, 0, bytes: 5000), It(2, 0, bytes: 3000) }, radius: 4);
        Eq("otherwise the larger file, as before", r.Groups[0].Canonical, 0);
        var big = It(1, 0, bytes: 5000, camera: false); big = Item(1, dhash: 0, bytes: 5000, w: 200, h: 200, capturedAt: t);
        r = Clusterer.Cluster(new List<Clusterer.Item> { big, It(2, 0, bytes: 3000, mime: "image/heic") }, radius: 4);
        Eq("more pixels still come first", r.Groups[0].Canonical, 0);
    }

    // ---------------------------------------------------------------- the save, file by file

    /// The list shown before a save (and saved after it) is what the save does: the same
    /// files under the same names, and every extra copy named with the copy it shadows.
    public static void TestPlanList()
    {
        Console.WriteLine("\nthe save, file by file");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        var dir = TempDir("pm-list");
        string src = Paths.Join(dir, "src"), @out = Paths.Join(dir, "out");
        Quietly(() => Directory.CreateDirectory(src));
        Catalog? c = null;
        try
        {
            WriteJPEG(Paths.Join(src, "A.jpg"), seed: 1, side: 200, exifDate: "2019:07:14 12:00:00");
            Quietly(() => File.Copy(Paths.Join(src, "A.jpg"), Paths.Join(src, "A copy.jpg")));
            WriteJPEG(Paths.Join(src, "B.jpg"), seed: 2, side: 200, exifDate: "2019:07:15 09:30:00");
            WriteJPEG(Paths.Join(src, "C.jpg"), seed: 3, side: 200);            // no date: keeps its name
            c = CatalogWithSource(dir, src);
            if (c == null) { Check("opens", false); return; }
            Analyse(c);

            var before = PlanList.Preview(c);
            var photos = before.Where(x => x.KindValue == PlanList.Kind.Photo).ToList();
            var left = before.Where(x => x.KindValue == PlanList.Kind.LeftOut).ToList();
            Eq("the preview lists every photo", photos.Count, 3);
            Eq("and the one extra copy", left.Count, 1);
            Check("naming the copy it is an extra of", left.FirstOrDefault() is { } l0 && Paths.FileName(l0.Kept).StartsWith("A", StringComparison.Ordinal));
            Check("an extra copy has no place in the library", left.All(x => x.Target.Length == 0));
            Eq("an undated photo keeps its name", photos.FirstOrDefault(x => x.Source.EndsWith(Paths.Sep + "C.jpg", StringComparison.Ordinal))?.Target, "Undated/C.jpg");
            var sm = Act.SummaryValue(c, options: new Act.Options());
            Check("the rename example is a real photo and its new name",
                  new[] { "A.jpg", "A copy.jpg", "B.jpg" }.Contains(sm.ExampleFrom) && sm.ExampleTo.StartsWith("2019/07/2019071", StringComparison.Ordinal));
            Eq("and it says so for a dated photo only", sm.ExampleTo.StartsWith("Undated/", StringComparison.Ordinal), false);
            var csv = PlanList.Csv(before);
            Eq("the CSV has a header and a row per file", csv.Split("\r\n").Count(x => x.Length > 0), 5);

            var r = OrNull(() => Act.Run(c, root: @out, workers: 2));
            if (r == null) { Check("runs", false); return; }
            Eq("three written", r.Written, 3);
            var after = PlanList.Done(c, root: @out);
            EqSet("afterwards the list holds what was written, under the names promised",
                  after.Where(x => x.KindValue == PlanList.Kind.Photo).Select(x => x.Target), photos.Select(x => x.Target));
            Check("and every one of them is there",
                  after.Where(x => x.KindValue == PlanList.Kind.Photo).All(x => File.Exists(Paths.Join(@out, x.Target.Split('/')))));
            Eq("with the extra copy still listed as left out", after.Count(x => x.KindValue == PlanList.Kind.LeftOut), 1);
            Check("and no file was written beside the photos for the list", !File.Exists(Paths.Join(@out, "PhotoMerge — saved.csv")));
        }
        finally { Remove(dir, c); }
    }

    // ---------------------------------------------------------------- saving again

    /// A clean library must never lose a file because its original went away (audit D1, D2):
    /// saving again after originals were deleted, or while a folder could not be read, used
    /// to remove the clean copies — by then possibly the only ones.
    public static void TestSaveAgain()
    {
        Console.WriteLine("\nsaving again after originals have gone");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        var dir = TempDir("pm-again");
        string src = Paths.Join(dir, "src"), trip = Paths.Join(src, "trip"), @out = Paths.Join(dir, "out");
        Quietly(() => Directory.CreateDirectory(trip));
        Catalog? c = null;
        try
        {
            var days = new[] { "01", "02", "03" };
            for (var i = 0; i < days.Length; i++)
                WriteJPEG(Paths.Join(src, $"p{i}.jpg"), seed: 40 + i, side: 200, exifDate: $"2021:06:{days[i]} 10:00:00");
            days = new[] { "01", "02" };
            for (var i = 0; i < days.Length; i++)
                WriteJPEG(Paths.Join(trip, $"t{i}.jpg"), seed: 50 + i, side: 200, exifDate: $"2021:07:{days[i]} 10:00:00");
            c = CatalogWithSource(dir, src);
            if (c == null) { Check("opens", false); return; }
            Ingest.ScanReport AnalyseReport()
            {
                var rep = Ingest.Scan(c); Ingest.Extract(c, workers: 2);
                Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
                return rep;
            }
            List<string> Library() => Jpgs(@out);
            AnalyseReport();
            Eq("five photographs are saved", OrNull(() => Act.Run(c, root: @out, workers: 2))?.Written, 5);
            var full = Library();

            // a folder that cannot be read is not a folder whose files are gone
            Lock(trip, "none");
            var denied = AnalyseReport();
            Eq("an unreadable folder's files are not forgotten", denied.Removed, 0);
            Quietly(() => Act.Run(c, root: @out, workers: 2));
            EqSeq("and saving again leaves the clean library whole", Library(), full);
            Lock(trip, "open");

            // the originals are deleted to free the card, one new photograph is added
            byte[]? p0 = null;
            try { p0 = File.ReadAllBytes(Paths.Join(src, "p0.jpg")); } catch { }
            RemoveFile(Paths.Join(src, "p0.jpg"));
            RemoveFile(Paths.Join(src, "p1.jpg"));
            WriteJPEG(Paths.Join(src, "p9.jpg"), seed: 49, side: 200, exifDate: "2021:08:01 10:00:00");
            var after = AnalyseReport();
            Eq("the deleted originals leave the catalog", after.Removed, 2);
            var second = OrNull(() => Act.Run(c, root: @out, workers: 2));
            Eq("the new photograph is written", second?.Written, 1);
            Eq("and the copies whose originals are gone are still there", Library().Count, 6);
            Check("each of them", full.All(x => Library().Contains(x)));
            Eq("they are counted as only copies", second?.OnlyCopies, 2);
            Eq("a third save changes nothing", OrNull(() => Act.Run(c, root: @out, workers: 2))?.Written, 0);
            Eq("and still keeps them", Library().Count, 6);

            // an original that comes back is recognised: nothing is written twice
            Quietly(() => { if (p0 != null) File.WriteAllBytes(Paths.Join(src, "p0.jpg"), p0); });
            AnalyseReport();
            var back = OrNull(() => Act.Run(c, root: @out, workers: 2));
            Eq("an original that returns is not written again", back?.Written, 0);
            Eq("and is no longer an only copy", back?.OnlyCopies, 1);
            Eq("the library is unchanged", Library().Count, 6);

            // undo removes what still has an original, never an only copy
            var u = Act.Undo(c, root: @out);
            Eq("undo removes the copies that have originals", u.Removed, 5);
            Eq("and keeps the one that is the only copy", u.OnlyCopies, 1);
            Eq("which is still on disk", Library().Count, 1);
        }
        finally { Lock(trip, "open"); Remove(dir, c); }
    }

    // ---------------------------------------------------------------- local difference

    /// Alike on the whole but different in one place is asked about, not merged — and a
    /// copy that was only re-encoded or resized still merges without asking (audit D3).
    public static void TestLocalDifference()
    {
        Console.WriteLine("\nalike on the whole, different in one place");
        var dir = TempDir("pm-local");
        try
        {
            byte[]? Thumb(string name) => Extractor.Extract(Paths.Join(dir, name), isImage: true)?.Thumb;
            var when = "2022:05:05 10:00:00";
            for (var seed = 1; seed <= 4; seed++)
            {
                WriteScene(Paths.Join(dir, $"o{seed}.jpg"), seed: seed, side: 1600, quality: 0.92, subjectAt: 0.30, exifDate: when);
                WriteScene(Paths.Join(dir, $"q{seed}.jpg"), seed: seed, side: 1600, quality: 0.30, subjectAt: 0.30, exifDate: when);
                WriteScene(Paths.Join(dir, $"s{seed}.jpg"), seed: seed, side: 400, quality: 0.60, subjectAt: 0.30, exifDate: when);
                WriteScene(Paths.Join(dir, $"m{seed}.jpg"), seed: seed, side: 1600, quality: 0.92, subjectAt: 0.36, exifDate: when);
                if (Thumb($"o{seed}.jpg") is not { } o || Thumb($"q{seed}.jpg") is not { } q || Thumb($"s{seed}.jpg") is not { } s
                    || Thumb($"m{seed}.jpg") is not { } m) { Check($"thumbs {seed}", false); continue; }
                Eq($"scene {seed}: a heavily re-encoded copy still merges", Clusterer.Verify(o, q), Clusterer.Verdict.Confirm);
                Eq($"scene {seed}: a small resized copy still merges", Clusterer.Verify(o, s), Clusterer.Verdict.Confirm);
                Check($"scene {seed}: the whole-frame mean cannot see the subject move", Clusterer.Measure(o, m).Hi <= Clusterer.ConfirmMAE);
                Eq($"scene {seed}: the same second, the subject moved — asked, not merged", Clusterer.Verify(o, m), Clusterer.Verdict.Review);
            }
            // through the cascade: found, and put to the person rather than dropped
            Clusterer.Item? ItemOf(int id, string name)
            {
                if (Extractor.Extract(Paths.Join(dir, name), isImage: true) is not { } f) return null;
                return new Clusterer.Item
                {
                    Id = id, Sha = f.Sha256, Pixel = f.PixelHash, Dhash = f.Dhash64, Bytes = 1, Width = f.Width, Height = f.Height,
                    Thumb = f.Thumb, CapturedAt = f.CapturedAt,
                };
            }
            if (ItemOf(1, "o1.jpg") is { } a && ItemOf(2, "q1.jpg") is { } b && ItemOf(3, "m1.jpg") is { } cc)
            {
                var r = Clusterer.Cluster(new List<Clusterer.Item> { a, b, cc }, radius: 8);
                EqSeq("the re-encode joins its original; the moved frame stays its own", r.Groups.Select(g => g.Members.Count).OrderBy(x => x), new[] { 1, 2 });
                Check("and the moved frame is on the list to be decided",
                      r.Pairs.Any(p => p.OutcomeValue == Clusterer.Pair.Outcome.Variant && (p.A == 3 || p.B == 3)));
                var said = Clusterer.Cluster(new List<Clusterer.Item> { a, b, cc }, radius: 8,
                                             decisions: new Dictionary<Clusterer.PairKey, bool> { [new Clusterer.PairKey(1, 3)] = true });
                Eq("a person who says they are the same has them merged", said.Groups.Count, 1);
            }
            else { Check("items", false); }
        }
        finally { RemoveDir(dir); }
    }

    // ---------------------------------------------------------------- which copy is kept

    public static void TestKeeper()
    {
        Console.WriteLine("\nwhich copy is kept");
        var dir = TempDir("pm-keep");
        string src = Paths.Join(dir, "src"), fakeTrash = Paths.Join(dir, "trash");
        foreach (var d in new[] { src, fakeTrash }) Quietly(() => Directory.CreateDirectory(d));
        Catalog? c = null;
        try
        {
            // is the file all there?
            var whole = Paths.Join(dir, "whole.jpg");
            WriteScene(whole, seed: 7, side: 480, quality: 0.9, subjectAt: 0.3);
            byte[] bytes;
            try { bytes = File.ReadAllBytes(whole); } catch { bytes = Array.Empty<byte>(); }
            Eq("a whole JPEG is whole", Integrity.Check(bytes), true);
            Eq("one cut at 97% is not", Integrity.Check(bytes[..(bytes.Length * 97 / 100)]), false);
            Eq("nor one cut in half", Integrity.Check(bytes[..(bytes.Length / 2)]), false);
            Eq("zero padding after the end is harmless", Integrity.Check(Concat(bytes, Repeat(0, 5000))), true);
            Eq("so is a clip appended to it, as a motion photo has",
               Integrity.Check(Concat(bytes, new byte[] { 0, 0, 0, 24 }, Utf8("ftypmp42"), Repeat(7, 9000))), true);
            var png = Paths.Join(dir, "whole.png");
            try
            {
                using var im = new MagickImage(whole);
                im.Settings.SetDefine(MagickFormat.Png, "exclude-chunk", "date,time");
                im.Write(png, MagickFormat.Png);
            }
            catch { }
            byte[] pb;
            try { pb = File.ReadAllBytes(png); } catch { pb = Array.Empty<byte>(); }
            Eq("a whole PNG is whole", Integrity.Check(pb), true);
            Eq("a cut PNG is not", Integrity.Check(pb[..(pb.Length * 9 / 10)]), false);
            Eq("a format it does not know is not judged", Integrity.Check(Utf8("II*\0 some tiff bytes here")), null);

            // the ranking: a damaged file never beats a whole one, however many pixels it claims
            var rk = Clusterer.Cluster(new List<Clusterer.Item>
            {
                new() { Id = 1, Sha = "a", Pixel = "p", Dhash = 1, Bytes = 9000, Width = 400, Height = 400, Thumb = Detailed(1), Damaged = true },
                new() { Id = 2, Sha = "b", Pixel = "p", Dhash = 1, Bytes = 5000, Width = 300, Height = 300, Thumb = Detailed(1) },
            }, radius: 4);
            Eq("a whole copy is kept over a larger one cut short", rk.Groups.FirstOrDefault()?.Canonical, 1);

            // end to end: the truncated original and its whole, smaller re-save
            WriteScene(Paths.Join(src, "big.jpg"), seed: 7, side: 480, quality: 0.9, subjectAt: 0.3);
            WriteScene(Paths.Join(src, "small.jpg"), seed: 7, side: 360, quality: 0.9, subjectAt: 0.3);
            Quietly(() =>
            {
                var b = File.ReadAllBytes(Paths.Join(src, "big.jpg"));
                File.WriteAllBytes(Paths.Join(src, "big.jpg"), b[..(b.Length * 97 / 100)]);
            });
            // and a pair where only the extra carries the date
            WriteScene(Paths.Join(src, "bare.jpg"), seed: 9, side: 480, quality: 0.9, subjectAt: 0.6);
            WriteScene(Paths.Join(src, "dated.jpg"), seed: 9, side: 360, quality: 0.9, subjectAt: 0.6, exifDate: "2020:02:02 10:00:00");
            c = CatalogWithSource(dir, src);
            if (c == null) { Check("opens", false); return; }
            Ingest.Scan(c); Ingest.Extract(c, workers: 2); Quietly(() => Pipeline.Cluster(c, radius: 4));
            string? Role(string name)
            {
                using var st = c.TryPrepare("SELECT m.role FROM member m JOIN file f ON f.id = m.file_id WHERE f.path LIKE ?;");
                if (st == null) return null;
                st.Bind(1, Under(name));
                return st.Step() ? st.Text(0) : null;
            }
            Eq("the catalog records the cut file", c.ScalarInt("SELECT COUNT(*) FROM file WHERE intact = 0;"), 1);
            // The grey band below the cut is a difference in one place, so the pair is put
            // to the person rather than merged; they say it is one photograph.
            int Fid(string name) => c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under(name)}';");
            Pipeline.Decide(c, Fid("big.jpg"), Fid("small.jpg"), same: true);
            Quietly(() => Pipeline.Cluster(c, radius: 4));
            Eq("the pair is still one photograph", c.ScalarInt("SELECT COUNT(*) FROM cluster WHERE size = 2;"), 2);
            Eq("the whole re-save is kept", Role("small.jpg"), "canonical");
            Eq("the cut original is the extra", Role("big.jpg"), "duplicate");
            // a catalog from before the check: the column is empty, and is filled on the next read
            c.TryTransaction(() => c.Run("UPDATE file SET intact = NULL;"));
            Ingest.Extract(c, workers: 2);
            Eq("an older catalog is checked once", c.ScalarInt("SELECT COUNT(*) FROM file WHERE intact IS NULL;"), 0);
            Eq("with the same answer", c.ScalarInt("SELECT COUNT(*) FROM file WHERE intact = 0;"), 1);

            // tidying moves files and rewrites none: an extra with the only date stays
            Eq("the larger copy without a date is kept", Role("bare.jpg"), "canonical");
            var plan = Tidy.PlanValue(c);
            Eq("the extra holding the only date is not a candidate", plan.Richer, 1);
            Eq("the other extra is", plan.Candidates.Count, 1);
            Eq("and is known to be a look-alike, not identical", plan.Candidates.FirstOrDefault()?.Identical, false);
            var r = Tidy.Run(c, trash: u =>
            {
                var d = Paths.Join(fakeTrash, Paths.FileName(u)); File.Move(u, d); return d;
            });
            Eq("one file goes to the Trash", r.Moved, 1);
            Check("the dated copy is still in its folder", File.Exists(Paths.Join(src, "dated.jpg")));
        }
        finally { Remove(dir, c); }
    }

    // ---------------------------------------------------------------- video dates

    public static void TestVideoDates()
    {
        Console.WriteLine("\nvideo dates");
        if (VideoExtractor.Ffmpeg is not { } ffmpeg) { Console.WriteLine("    (ffmpeg not installed — skipped)"); return; }
        var dir = TempDir("pm-vid");
        try
        {
            string Clip(string name, string[] meta)
            {
                var u = Paths.Join(dir, name);
                var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=24:duration=2" }
                                  .Concat(meta).Concat(new[] { "-c:v", "libx264", "-pix_fmt", "yuv420p", u }))
                    psi.ArgumentList.Add(a);
                try
                {
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEnd();
                    p.WaitForExit();
                }
                catch { }
                return u;
            }
            // as an Android phone, a GoPro or a drone writes it: the container's date and nothing else
            var plain = VideoExtractor.Extract(Clip("android.mp4", new[] { "-metadata", "creation_time=2020-05-05T10:00:00Z" }));
            Eq("a clip with only a container date is dated by it (audit R1)",
               plain?.UtcInstant, Resolver.Epoch("2020:05:05 10:00:00", "+00:00"));
            Eq("that is an instant, not a wall clock", plain?.CapturedAt, null);
            var none = VideoExtractor.Extract(Clip("bare.mp4", Array.Empty<string>()));
            Eq("a clip with no date at all has none", none?.UtcInstant, null);
        }
        finally { RemoveDir(dir); }
    }

    // ---------------------------------------------------------------- moving

    public static void TestMove()
    {
        Console.WriteLine("\nmoving into a clean library");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        (string Dir, string Src, string Out, Catalog C)? SetUp(string name)
        {
            var dir = TempDir($"pm-move-{name}");
            string src = Paths.Join(dir, "src"), @out = Paths.Join(dir, "out");
            Quietly(() => Directory.CreateDirectory(src));
            WriteJPEG(Paths.Join(src, "a.jpg"), seed: 61, side: 240, exifDate: "2022:03:01 09:00:00");
            Quietly(() => File.Copy(Paths.Join(src, "a.jpg"), Paths.Join(src, "a copy.jpg")));
            WriteJPEG(Paths.Join(src, "b.jpg"), seed: 62, side: 240);                 // undated: nothing to write
            WriteScene(Paths.Join(src, "s1.jpg"), seed: 63, side: 480, quality: 0.9, subjectAt: 0.4, exifDate: "2022:03:02 09:00:00");
            WriteScene(Paths.Join(src, "s2.jpg"), seed: 63, side: 360, quality: 0.9, subjectAt: 0.4, exifDate: "2022:03:02 09:00:00");
            var c = CatalogWithSource(dir, src);
            if (c == null) return null;
            Analyse(c);
            return (dir, src, @out, c);
        }

        // originals to the Trash, put back, then Undo: everything where it was (found
        // driving the app on real photographs: Undo left the look-alikes parked)
        {
            if (SetUp("trash-undo") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                var trash = Paths.Join(dir, "trash");
                Quietly(() => Directory.CreateDirectory(trash));
                Func<string, string> toTrash = u =>
                {
                    var d = Paths.Join(trash, Guid.NewGuid().ToString().ToUpperInvariant() + "-" + Paths.FileName(u));
                    File.Move(u, d); return d;
                };
                var before = Jpgs(src);
                var r = OrNull(() => Act.Run(c, root: @out, mode: new Act.Mode { Move = true, Removal = Act.Removal.Trash }, workers: 2,
                                             trash: toTrash, trashFolder: _ => trash));
                EqSeq("moved: the source is empty", Jpgs(src), new List<string>());
                Eq("one look-alike parked", r?.Parked, 1);
                var back = Tidy.Restore(c, trashFolder: _ => trash);
                Eq("every original comes back from the Trash", back.Restored, 3);
                var u = Act.Undo(c, root: @out);
                Eq("the rewritten copies are removed, their originals being back", u.Removed, 2);
                Eq("the renamed one moves back", u.MovedBack, 1);
                Eq("the look-alike is put back too", u.Unparked, 1);
                EqSeq("the source is exactly as it was", Jpgs(src), before);
                EqSeq("the library is empty", Jpgs(@out), new List<string>());
                Check("and the parked folder is gone", !Exists(Act.ParkFolder(Act.CanonicalRoot(@out))));
                Eq("no parked record is left", c.ScalarInt("SELECT COUNT(*) FROM parked;"), 0);
            }
            finally { Remove(dir, c); }
        }

        // removing originals once their copy is verified
        {
            if (SetUp("delete") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                Eq("three photographs from five files", c.ScalarInt("SELECT COUNT(*) FROM cluster;"), 3);
                var before = BytesUnder(dir);
                var mode = new Act.Mode { Move = true, Removal = Act.Removal.Delete };
                var sp = Act.Space(c, root: @out, mode: mode, workers: 2);
                Check("moving asks for far less room than the library's size", sp.Need < 600_000_000, $"need {sp.Need}");
                var r = OrNull(() => Act.Run(c, root: @out, mode: mode, workers: 2));
                Eq("the identical extra goes first", r?.Extras.Moved, 1);
                Eq("the look-alike is moved beside the library for a person to check", r?.Parked, 1);
                var parkDir = Act.ParkFolder(Act.CanonicalRoot(@out));
                Eq("named after the photograph it resembles",
                   Jpgs(parkDir).Select(x => (bool?)(x.EndsWith(" ~ s2.jpg", StringComparison.Ordinal) && x.StartsWith("20220302_090000", StringComparison.Ordinal))).FirstOrDefault(), true);
                Check("and is byte for byte the file it was",
                      Jpgs(parkDir).Select(x => Extractor.ShaOfFile(Paths.Join(parkDir, x.Split('/')))).FirstOrDefault()
                      == c.ScalarText($"SELECT sha256 FROM file WHERE path LIKE '{Under("s2.jpg")}';"));
                Eq("two photographs are written with their dates", r?.Written, 2);
                Eq("the one with nothing to write is renamed into place", r?.Moved, 1);
                Eq("both originals leave once their copies are verified", r?.Released, 2);
                Eq("nothing failed", r?.Failed, 0);
                Eq("the clean library has the three photographs", Jpgs(@out).Count, 3);
                EqSeq("the source holds no photographs", Jpgs(src), new List<string>());
                Check("the space in use did not grow", BytesUnder(dir) <= before, $"{before} → {BytesUnder(dir)}");
                Check("every file in the library still decodes",
                      Jpgs(@out).All(x => Extractor.Extract(Paths.Join(@out, x.Split('/')), isImage: true)?.PixelHash != null));

                var r2 = OrNull(() => Act.Run(c, root: @out, mode: mode, workers: 2));
                Eq("running again writes nothing twice", (r2?.Written ?? 0) + (r2?.Moved ?? 0), 0);
                Eq("the library is unchanged", Jpgs(@out).Count, 3);

                // the catalog still lists originals that are no longer there: removing "what was
                // written" now must not remove the only copies
                var u = Act.Undo(c, root: @out);
                Eq("undo removes nothing whose original is gone", u.Removed, 0);
                Eq("the file that was only renamed goes back where it was", u.MovedBack, 1);
                Check("under its own name", File.Exists(Paths.Join(src, "b.jpg")));
                Eq("the two rewritten ones stay: they are the photographs now", u.OnlyCopies, 2);
                Eq("the look-alike stays parked: the photograph it resembles is gone for good", u.StillParked, 1);
                Eq("so nothing is put back", u.Unparked, 0);
                Eq("and are still on disk", Jpgs(@out).Count, 2);

                // a rescan forgets the originals; saving again keeps what is there
                Analyse(c);
                var r3 = OrNull(() => Act.Run(c, root: @out, mode: mode, workers: 2));
                Eq("after a rescan the moved files are only copies", r3?.OnlyCopies, 2);
                EqSeq("and the parked look-alike has not come in as a photograph of its own", Jpgs(@out).Where(x => x.Contains("_2.")), new List<string>());
                Eq("and the returned file moves in again", r3?.Moved, 1);
                Eq("three photographs, none lost", Jpgs(@out).Count, 3);
            }
            finally { Remove(dir, c); }
        }

        // sending originals to the Trash
        {
            if (SetUp("trash") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                var bin = Paths.Join(dir, "bin");
                Quietly(() => Directory.CreateDirectory(bin));
                Func<string, string> toBin = u =>
                {
                    var d = Paths.Join(bin, Guid.NewGuid().ToString().ToUpperInvariant() + "-" + Paths.FileName(u));
                    File.Move(u, d); return d;
                };
                var r = OrNull(() => Act.Run(c, root: @out, mode: new Act.Mode { Move = true, Removal = Act.Removal.Trash, LookAlikes = true },
                                             workers: 2, trash: toBin, trashFolder: _ => bin));
                Eq("both extras go, the look-alike once its kept copy is verified", r?.Extras.Moved, 2);
                Eq("and both rewritten originals", r?.Released, 2);
                int? inBin = null;
                try { inBin = Directory.GetFileSystemEntries(bin).Length; } catch { }
                Eq("four files are in the Trash", inBin, 4);
                Eq("each recorded, so it can be put back", c.ScalarInt("SELECT COUNT(*) FROM trashed WHERE trash_path != '';"), 4);
                EqSeq("the source holds no photographs", Jpgs(src), new List<string>());
                var back = Tidy.Restore(c, trashFolder: _ => bin);
                Eq("putting back returns all four", back.Restored, 4);
                EqSeq("to where they were", Jpgs(src), new[] { "a copy.jpg", "a.jpg", "s1.jpg", "s2.jpg" });
                Eq("and the library is untouched by that", Jpgs(@out).Count, 3);
            }
            finally { Remove(dir, c); }
        }

        // nothing leaves an Apple Photos library
        {
            var dir = TempDir("pm-move-lib");
            string lib = Paths.Join(dir, "My.photoslibrary", "originals"), @out = Paths.Join(dir, "out");
            Quietly(() => Directory.CreateDirectory(lib));
            Catalog? c = null;
            try
            {
                WriteJPEG(Paths.Join(lib, "L.jpg"), seed: 71, side: 240, exifDate: "2022:05:01 09:00:00");
                Quietly(() => File.Copy(Paths.Join(lib, "L.jpg"), Paths.Join(lib, "L2.jpg")));
                WriteJPEG(Paths.Join(lib, "U.jpg"), seed: 72, side: 240);
                c = CatalogWithSource(dir, lib);
                if (c == null) { Check("opens", false); return; }
                Analyse(c);
                var r = OrNull(() => Act.Run(c, root: @out, mode: new Act.Mode { Move = true, Removal = Act.Removal.Delete, LookAlikes = true }, workers: 2));
                Eq("from a Photos library, photographs are copied", r?.Written ?? 0, 2);
                Eq("none is renamed out of it", r?.Moved, 0);
                Eq("none is removed from it", (r?.Released ?? 0) + (r?.Extras.Moved ?? 0), 0);
                Eq("its three files are all still there", Jpgs(lib).Count, 3);
            }
            finally { Remove(dir, c); }
        }
    }

    // ---------------------------------------------------------------- save rules

    public static void TestSaveRules()
    {
        Console.WriteLine("\nwhere a clean library may go, and what a second save may remove");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        var dir = TempDir("pm-rules");
        string src = Paths.Join(dir, "Photos"), @out = Paths.Join(dir, "out"), out2 = Paths.Join(dir, "out2");
        Quietly(() => Directory.CreateDirectory(src));
        Catalog? c = null;
        try
        {
            WriteScene(Paths.Join(src, "big.jpg"), seed: 81, side: 480, quality: 0.9, subjectAt: 0.4, exifDate: "2022:06:01 09:00:00");
            WriteScene(Paths.Join(src, "small.jpg"), seed: 81, side: 360, quality: 0.9, subjectAt: 0.4, exifDate: "2022:06:01 09:00:00");
            WriteJPEG(Paths.Join(src, "z.jpg"), seed: 82, side: 240, exifDate: "2022:06:02 09:00:00");
            c = CatalogWithSource(dir, src);
            if (c == null) { Check("opens", false); return; }
            Analyse(c);
            string Refused(string root)
            {
                try { Act.Check(c, root: Act.CanonicalRoot(root)); return "allowed"; }
                catch (Act.Refusal.InsideSource) { return "inside"; }
                catch (Act.Refusal.ContainsSource) { return "contains"; }
                catch (Act.Refusal.OtherLibrary) { return "other"; }
                catch (Exception e) { return e is Act.Refusal ? e.ToString() : e.Message; }
            }

            // audit R6: the same folder, spelled another way
            Eq("a destination inside a source is refused", Refused(Paths.Join(src, "clean")), "inside");
            var link = Paths.Join(dir, "shortcut");
            if (SymLink(link, src)) Eq("so is one reached through a link", Refused(Paths.Join(link, "clean")), "inside");
            else Console.WriteLine("    (links cannot be made here — skipped: so is one reached through a link)");
            var caseOnly = Paths.Join(dir, "PHOTOS");
            if (Exists(caseOnly))           // a case-insensitive disk, as most Macs and every Windows drive have
            {
                Eq("and one spelled in another case", Refused(Paths.Join(caseOnly, "clean")), "inside");
            }
            string holder = Paths.Join(dir, "holder"), inner = Paths.Join(holder, "inner");
            Quietly(() => Directory.CreateDirectory(holder));
            if (SymLink(inner, src))
            {
                c.TryTransaction(() =>
                {
                    using var st = c.Prepare("INSERT INTO source(path, added_at) VALUES(?,1);");
                    st.Bind(1, inner).Done();
                });
                Check("a destination holding a source is refused", Refused(dir) != "allowed");
                c.TryTransaction(() => c.Run("DELETE FROM source WHERE added_at = 1;"));
            }
            else Console.WriteLine("    (links cannot be made here — skipped: a destination holding a source is refused)");
            Quietly(() => Directory.Delete(holder, true));
            Eq("a folder beside the source is fine", Refused(@out), "allowed");
            // an interrupted Undo leaves the folders it emptied: they are not "files already there"
            Quietly(() => Directory.CreateDirectory(Paths.Join(@out, "2022", "06")));
            Eq("empty folders do not make a destination occupied", Refused(@out), "allowed");
            WriteText(Paths.Join(@out, "2022", "06", "mine.txt"), "x");
            Check("a file of the person's own does", Refused(@out).Contains("already has files"));
            Quietly(() => Directory.Delete(@out, true));

            Eq("two photographs are saved", OrNull(() => Act.Run(c, root: @out, workers: 2))?.Written, 2);
            var first = Jpgs(@out);

            // audit D10: a second destination is not allowed to wipe the first one's record
            Eq("a second destination is refused", Refused(out2), "other");
            Eq("and the first library's record is whole", c.ScalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 2);
            var r2 = OrNull(() => Act.Run(c, root: out2, replacing: true, workers: 2));
            Eq("with the person's word a new library is started", r2?.Written, 2);
            EqSeq("the first library's files are not touched", Jpgs(@out), first);
            Eq("and it is no longer tracked", c.ScalarInt($"SELECT COUNT(*) FROM output WHERE root != '{Act.CanonicalRoot(out2)}';"), 0);

            // audit D9: a keeper change whose replacement cannot be written must not take the
            // photograph out of the library
            var small = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("small.jpg")}';");
            var big = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("big.jpg")}';");
            Pipeline.Keep(c, small, siblings: new List<int> { small, big });
            Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
            byte[]? smallBytes = null;
            try { smallBytes = File.ReadAllBytes(Paths.Join(src, "small.jpg")); } catch { }
            RemoveFile(Paths.Join(src, "small.jpg"));      // the new keeper cannot be read
            var r3 = OrNull(() => Act.Run(c, root: out2, workers: 2));
            Eq("the replacement fails", r3?.Failed, 1);
            Eq("and the copy it would have replaced is held back, not deleted", r3?.HeldBack, 1);
            Eq("so the library still has both photographs", Jpgs(out2).Count, 2);
            Check("one of them set aside under its marker", Jpgs(out2).Any(x => x.Contains(Act.RetiredMarker)));
            // the keeper comes back: the replacement is written, the old copy goes, the name is reused
            Quietly(() => { if (smallBytes != null) File.WriteAllBytes(Paths.Join(src, "small.jpg"), smallBytes); });
            var r4 = OrNull(() => Act.Run(c, root: out2, workers: 2));
            Eq("once it can be written it is", r4?.Written, 1);
            Eq("nothing is held back any more", r4?.HeldBack, 0);
            Eq("the library has one file per photograph again", Jpgs(out2).Count, 2);
            Check("under plain names", !Jpgs(out2).Any(x => x.Contains(Act.RetiredMarker) || x.Contains("_2.")), Show(Jpgs(out2)));

            // audit D6: one file under two names is not two copies
            var twin = Paths.Join(src, "z twin.jpg");
            HardLink(Paths.Join(src, "z.jpg"), twin);
            Ingest.Scan(c); Ingest.Extract(c, workers: 2); Quietly(() => Pipeline.Cluster(c, radius: 4));
            var bin = Paths.Join(dir, "bin"); Quietly(() => Directory.CreateDirectory(bin));
            var tr = Tidy.Run(c, trash: u => { var d = Paths.Join(bin, Paths.FileName(u)); File.Move(u, d); return d; });
            Check("a second name for the kept file is not removed as its duplicate",
                  tr.Reasons.Any(x => x.Contains("another name")), $"moved {tr.Moved}, skipped {tr.Skipped}, reasons {Show(tr.Reasons)}");
            Check("both names are still there", File.Exists(twin) && File.Exists(Paths.Join(src, "z.jpg")));
        }
        finally { Remove(dir, c); }
    }

    // ---------------------------------------------------------------- review 3

    private static (string Dir, string Src, string Out, Catalog C)? Fresh(string prefix, string name)
    {
        var dir = TempDir($"{prefix}-{name}");
        var src = Paths.Join(dir, "src");
        Quietly(() => Directory.CreateDirectory(src));
        var c = CatalogWithSource(dir, src);
        if (c == null) return null;
        return (dir, src, Paths.Join(dir, "out"), c);
    }

    public static void TestReview3()
    {
        Console.WriteLine("\nwhat the second independent review found");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        List<string> JpgsAnyCase(string d) => Subpaths(d).Where(p => p.ToLowerInvariant().EndsWith(".jpg", StringComparison.Ordinal)).ToList();
        var del = new Act.Mode { Move = true, Removal = Act.Removal.Delete };

        // 1. a new card reuses the names of photographs already moved
        {
            if (Fresh("pm-r3", "reuse") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteJPEG(Paths.Join(src, "IMG_0001.JPG"), seed: 201, side: 240);
                WriteJPEG(Paths.Join(src, "IMG_0002.JPG"), seed: 202, side: 240, exifDate: "2021:05:06 10:11:12");
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, mode: del, workers: 2));
                var moved = JpgsAnyCase(@out);
                Eq("two photographs are moved", moved.Count, 2);
                var shas = moved.Select(x => Extractor.ShaOfFile(Paths.Join(@out, x.Split('/')))).ToList();
                WriteJPEG(Paths.Join(src, "IMG_0001.JPG"), seed: 301, side: 240);
                WriteJPEG(Paths.Join(src, "IMG_0002.JPG"), seed: 302, side: 240, exifDate: "2022:01:01 01:01:01");
                var u = Act.Undo(c, root: @out);
                Eq("undo does not take a new file at the old path for the original", u.Removed, 0);
                EqSeq("both moved photographs are still in the library", moved.Select(x => Extractor.ShaOfFile(Paths.Join(@out, x.Split('/')))), shas);
                // and without Undo: a rescan and another save
                Analyse(c);
                var r = OrNull(() => Act.Run(c, root: @out, mode: del, workers: 2));
                Check("the earlier photographs survive a second move", moved.All(x => File.Exists(Paths.Join(@out, x.Split('/')))));
                Eq("and the new card's two are added", (r?.Written ?? 0) + (r?.Moved ?? 0), 2);
                Eq("four photographs in the library", JpgsAnyCase(@out).Count, 4);
            }
            finally { Remove(dir, c); }
        }

        // 2. a destination that is a link into a source
        {
            if (Fresh("pm-r3", "link") is not var (dir, src, _, c)) { Check("opens", false); return; }
            try
            {
                Quietly(() => Directory.CreateDirectory(Paths.Join(src, "clean")));
                WriteJPEG(Paths.Join(src, "a.jpg"), seed: 211, side: 240);
                var link = Paths.Join(dir, "outlink");
                if (SymLink(link, Paths.Join(src, "clean")))
                {
                    Analyse(c);
                    var refused = false;
                    try { Act.Check(c, root: Act.CanonicalRoot(link)); } catch (Act.Refusal.InsideSource) { refused = true; } catch { }
                    Check("a link whose target is inside a source is refused", refused);
                    Check("and a move through it does nothing", OrNull(() => Act.Run(c, root: link, mode: del, workers: 2)) == null
                          && File.Exists(Paths.Join(src, "a.jpg")));
                }
                else Console.WriteLine("    (links cannot be made here — skipped: a link whose target is inside a source)");
            }
            finally { Remove(dir, c); }
        }

        // 3. files that share only their first frame are not identical
        {
            if (Fresh("pm-r3", "frames") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                void Gif(string name, int frames)
                {
                    try
                    {
                        using var all = new MagickImageCollection();
                        for (var i = 0; i < frames; i++)
                        {
                            var px = new byte[200 * 150 * 3];
                            FillRect(px, 200, 150, 0, 0, 200, 150, B(0.2), B(0.4), B(0.7));
                            FillRect(px, 200, 150, 20, 30, 60, 40, 255, 255, 0);
                            if (i > 0) FillRect(px, 200, 150, 100 + i * 5, 80, 30, 30, 255, 0, 0);
                            var img = new MagickImage();
                            img.ReadPixels(px, new PixelReadSettings(200, 150, StorageType.Char, PixelMapping.RGB));
                            all.Add(img);
                        }
                        all.Write(Paths.Join(src, name), MagickFormat.Gif);
                    }
                    catch { }
                }
                Gif("long.gif", frames: 8); Gif("short.gif", frames: 2);
                Analyse(c);
                var plan = Tidy.PlanValue(c, rewriting: true);
                if (plan.Candidates.Count == 1)
                {
                    Eq("two animations that only start alike are not identical", plan.Candidates.FirstOrDefault()?.Identical, false);
                    var r = OrNull(() => Act.Run(c, root: @out, mode: del, workers: 2));
                    Eq("so a move deletes neither", r?.Extras.Moved, 0);
                    var all = Subpaths(dir).Where(x => x.EndsWith(".gif", StringComparison.Ordinal)).ToList();
                    Eq("both animations still exist", all.Count, 2);
                }
                else
                {
                    Check("the two animations are not grouped at all", plan.Candidates.Count == 0);
                }
            }
            finally { Remove(dir, c); }
        }

        // 4. the extra holding the only date goes only after the kept copy has it
        {
            if (Fresh("pm-r3", "date") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteScene(Paths.Join(src, "bare.jpg"), seed: 221, side: 480, quality: 0.9, subjectAt: 0.5);
                WriteScene(Paths.Join(src, "dated.jpg"), seed: 221, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:04 10:00:00");
                Analyse(c);
                // the kept copy cannot be written: it vanishes before the run
                byte[]? kept = null;
                try { kept = File.ReadAllBytes(Paths.Join(src, "bare.jpg")); } catch { }
                RemoveFile(Paths.Join(src, "bare.jpg"));
                var all = del with { LookAlikes = true };
                var r = OrNull(() => Act.Run(c, root: @out, mode: all, workers: 2));
                Eq("the kept copy's write fails", r?.Failed, 1);
                Check("and the extra with the only date is still there", File.Exists(Paths.Join(src, "dated.jpg")));
                Quietly(() => { if (kept != null) File.WriteAllBytes(Paths.Join(src, "bare.jpg"), kept); });
                var r2 = OrNull(() => Act.Run(c, root: @out, mode: all, workers: 2));
                Eq("once the kept copy is written", r2?.Written, 1);
                Eq("the extra goes", r2?.Extras.Moved, 1);
                var written = JpgsAnyCase(@out).Select(x => Paths.Join(@out, x.Split('/'))).FirstOrDefault();
                Eq("and the library file carries its date", written == null ? null : Extractor.Extract(written, isImage: true)?.CapturedAt, "2021:05:04 10:00:00");
            }
            finally { Remove(dir, c); }
        }

        // 5. the camera's name travels with the date
        {
            if (Fresh("pm-r3", "camera") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteScene(Paths.Join(src, "bare.jpg"), seed: 231, side: 480, quality: 0.9, subjectAt: 0.5);
                WriteScene(Paths.Join(src, "cam.jpg"), seed: 231, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:04 10:00:00");
                Quietly(() =>
                {
                    using var et = new ExifTool();
                    et.Write(Paths.Join(src, "cam.jpg"), new Dictionary<string, string> { ["EXIF:Make"] = "Acme", ["EXIF:Model"] = "Pocket 3" });
                });
                Analyse(c);
                Eq("the larger copy with no camera is kept", c.ScalarText("SELECT f.rel_path FROM member m JOIN file f ON f.id = m.file_id WHERE m.role = 'canonical';"), "bare.jpg");
                Quietly(() => Act.Run(c, root: @out, workers: 2));
                var f = JpgsAnyCase(@out).Select(x => Extractor.Extract(Paths.Join(@out, x.Split('/')), isImage: true)).FirstOrDefault();
                Eq("the saved copy names the camera its other copy recorded", f?.Model, "Pocket 3");
                Eq("and its maker", f?.Make, "Acme");
            }
            finally { Remove(dir, c); }
        }

        // 6. a copy set aside, then wanted again
        {
            if (Fresh("pm-r3", "again") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteScene(Paths.Join(src, "big.jpg"), seed: 241, side: 480, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12");
                WriteScene(Paths.Join(src, "small.jpg"), seed: 241, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12");
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, workers: 2));
                var big = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("big.jpg")}';");
                var small = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("small.jpg")}';");
                Pipeline.Keep(c, small, siblings: new List<int> { big, small }); Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
                Act.Prepare(c, root: Act.CanonicalRoot(@out));            // as a run stopped before writing anything
                Check("the old copy is set aside", JpgsAnyCase(@out).Any(x => x.Contains(Act.RetiredMarker)));
                Pipeline.Keep(c, big, siblings: new List<int> { big, small }); Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
                var r = OrNull(() => Act.Run(c, root: @out, workers: 2));
                Eq("changing back needs nothing written", r?.Written, 0);
                Eq("nothing is held back", r?.HeldBack, 0);
                EqSeq("and the library shows the photograph under its plain name", JpgsAnyCase(@out), new[] { "2021/05/20210501_101112.jpg" });
            }
            finally { Remove(dir, c); }
        }

        // 7. a box that claims to be larger than any file
        var bad = Concat(new byte[] { 0, 0, 0, 20 }, Utf8("ftypisom"), Repeat(0, 8));
        bad = Concat(bad, new byte[] { 0, 0, 0, 1 }, Utf8("mdat"), new byte[] { 0x7F }, Repeat(0xFF, 7));
        Eq("an absurd box size is a cut file, not a crash", Integrity.Check(bad), false);
        var whole = Concat(new byte[] { 0, 0, 0, 20 }, Utf8("ftypisom"), Repeat(0, 8));
        whole = Concat(whole, new byte[] { 0, 0, 0, 16 }, Utf8("mdat"), Repeat(1, 8));
        Eq("a whole file is whole", Integrity.Check(whole), true);
        Eq("and stays whole with a few stray bytes after it", Integrity.Check(Concat(whole, new byte[] { 10, 0, 0 })), true);

        // names
        Eq("an hour of one digit needs AM or PM", Names.ClaimValue("report 2021-03-04 3-10-22 final.jpg"), null);
        Eq("a downloaded copy of an epoch name is still dated", Names.ClaimValue("wx_camera_1500000000(1).jpg"),
           new Names.Claim.Utc(1500000000.0, "epoch filename (UTC)"));
        Eq("so is one with a space before the number", Names.ClaimValue("1500000000 (1).jpg"), new Names.Claim.Utc(1500000000.0, "epoch filename (UTC)"));
        Eq("a camera counter of ten digits is not a date", Names.ClaimValue("IMG_1234567890.jpg"), null);
        Eq("a TIFF called .jpg is written as a TIFF", Act.OutputExtension("/x/K4.jpg", mime: "image/tiff"), "tif");
        Eq("a RAW still keeps its name", Act.OutputExtension("/x/K4.NEF", mime: "image/tiff"), "nef");
    }

    // ---------------------------------------------------------------- review 4

    /// The review after the Chinese option: move mode, Undo, and set-aside copies.
    public static void TestReview4()
    {
        Console.WriteLine("\nwhat the review after 1.0.2 found");
        if (ExifTool.Locate() == null) { Console.WriteLine("    (exiftool not installed — skipped)"); return; }
        List<string> Files(string d, string ext = ".jpg") => Subpaths(d).Where(p => p.ToLowerInvariant().EndsWith(ext, StringComparison.Ordinal)).ToList();
        /// A PNG of blocks; `spot` paints one small square differently; `note` changes only metadata.
        void Png(string path, int @base = 0, bool spot = false, string? note = null)
        {
            var px = new byte[400 * 300 * 3];
            for (var i = 0; i < 12; i++)
                FillRect(px, 400, 300, (i * 37 + @base) % 360, (i * 53 + @base * 3) % 260, 80, 60,
                         B((i % 3) / 3.0), B((i % 4) / 4.0), B((i % 5) / 5.0));
            if (spot) FillRect(px, 400, 300, 200, 150, 2, 2, 255, 0, 255);
            WritePixels(path, px, 400, 300, MagickFormat.Png, note: note);
        }
        var del = new Act.Mode { Move = true, Removal = Act.Removal.Delete };

        // 1. the same fingerprint is not the same picture
        {
            if (Fresh("pm-r4", "pixels") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                Png(Paths.Join(src, "a.png")); Png(Paths.Join(src, "a-tagged.png"), note: "tagged");
                Png(Paths.Join(src, "b.png"), @base: 90); Png(Paths.Join(src, "b-spot.png"), @base: 90, spot: true);
                Eq("the same pixels with other metadata compare equal",
                   Tidy.SamePixels(Paths.Join(src, "a.png"), Paths.Join(src, "a-tagged.png")), true);
                Eq("a two-pixel retouch does not", Tidy.SamePixels(Paths.Join(src, "b.png"), Paths.Join(src, "b-spot.png")), false);
                Analyse(c);
                // the retouch made to share the catalog's fingerprint, as a small edit can
                Quietly(() => c.Run($"UPDATE file SET pixel_hash = (SELECT pixel_hash FROM file WHERE path LIKE '{Under("b.png")}') WHERE path LIKE '{Under("b-spot.png")}';"));
                Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
                var plan = Tidy.PlanValue(c, rewriting: true);
                Eq("no pair with different bytes is called identical", plan.Candidates.Count(x => x.Identical), 0);
                Quietly(() => Act.Run(c, root: @out, mode: del, workers: 2));
                var all = Subpaths(dir).Where(x => x.EndsWith(".png", StringComparison.Ordinal)).ToList();
                Check("the retouched copy is set aside for a person, not removed", all.Any(x => x.StartsWith("out look-alikes to check", StringComparison.Ordinal)), Show(all));
                Eq("four files became three: only the true twin went", all.Count, 3);
            }
            finally { Remove(dir, c); }
        }

        // 2. an identical extra whose name holds the only date waits for its kept copy
        {
            if (Fresh("pm-r4", "named") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                // the same picture; the copy without a date has a caption, so it is the larger
                // file and the one kept
                WriteJPEG(Paths.Join(src, "IMG_20200501_120000.jpg"), seed: 401, side: 240);
                Quietly(() => File.Copy(Paths.Join(src, "IMG_20200501_120000.jpg"), Paths.Join(src, "AAA.jpg")));
                Quietly(() =>
                {
                    using var et = new ExifTool();
                    et.Write(Paths.Join(src, "AAA.jpg"), new Dictionary<string, string> { ["XMP:Description"] = "a caption long enough to make this the larger file" });
                });
                Analyse(c);
                Eq("the copy without the date is the one kept", c.ScalarText("SELECT f.rel_path FROM member m JOIN file f ON f.id = m.file_id WHERE m.role = 'canonical';"), "AAA.jpg");
                Eq("Tidy in place refuses the extra: it would be the only record", Tidy.PlanValue(c).Richer, 1);
                var first = Tidy.Run(c, removal: Act.Removal.Delete, identicalOnly: true, rewriting: true, holdEvidence: true);
                Eq("the first pass of a move leaves it", first.Moved, 0);
                Check("so the date is still on disk", File.Exists(Paths.Join(src, "IMG_20200501_120000.jpg")));
                var r = OrNull(() => Act.Run(c, root: @out, mode: del, workers: 2));
                Eq("once the kept copy is written it goes", r?.Extras.Moved, 1);
                EqSeq("the library holds the photograph under its date", Files(@out), new[] { "2020/05/20200501_120000.jpg" });
                Check("with the date written in", Files(@out).Select(x => Extractor.Extract(Paths.Join(@out, x.Split('/')), isImage: true)?.CapturedAt).FirstOrDefault()
                      ?.StartsWith("2020:05:01", StringComparison.Ordinal) == true);
            }
            finally { Remove(dir, c); }
        }

        // 3. room for a rewrite: the copy and exiftool's own file, per worker
        {
            if (Fresh("pm-r4", "space") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteJPEG(Paths.Join(src, "a.jpg"), seed: 411, side: 240, exifDate: "2022:03:01 09:00:00");
                Analyse(c);
                long size = c.ScalarInt("SELECT size FROM file LIMIT 1;");
                var gone = Act.Space(c, root: @out, mode: del, workers: 3).Need;
                var trashed = Act.Space(c, root: @out, mode: new Act.Mode { Move = true, Removal = Act.Removal.Trash }, workers: 3).Need;
                Check("removing originals counts two copies per worker", gone >= size * 2 * 3 + 500_000_000, $"{gone}");
                Check("sending them to the Trash counts the copy kept plus one per worker", trashed >= size + size * 3 + 500_000_000, $"{trashed}");
            }
            finally { Remove(dir, c); }
        }

        // 4. a move stopped, rescanned and continued: Undo still moves every photo back
        {
            if (Fresh("pm-r4", "continue") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteJPEG(Paths.Join(src, "u1.jpg"), seed: 421, side: 240);
                WriteJPEG(Paths.Join(src, "u2.jpg"), seed: 422, side: 240);
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, mode: del, workers: 2));
                EqSeq("both are moved in", Files(src), new List<string>());
                Analyse(c);                                           // the rescan after Stop
                WriteJPEG(Paths.Join(src, "u3.jpg"), seed: 423, side: 240);
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, mode: del, workers: 2));   // Continue moving
                var u = Act.Undo(c, root: @out);
                Eq("Undo moves all three back", u.MovedBack, 3);
                Eq("none is called an only copy", u.OnlyCopies, 0);
                EqSeq("the source is as it was", Files(src), new[] { "u1.jpg", "u2.jpg", "u3.jpg" });
            }
            finally { Remove(dir, c); }
        }

        // 4b. a row that was never written is not an only copy
        {
            if (Fresh("pm-r4", "phantom") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteJPEG(Paths.Join(src, "a.jpg"), seed: 431, side: 240, exifDate: "2022:03:01 09:00:00");
                WriteJPEG(Paths.Join(src, "b.jpg"), seed: 432, side: 240, exifDate: "2022:03:02 09:00:00");
                Analyse(c);
                RemoveFile(Paths.Join(src, "a.jpg"));
                var r = OrNull(() => Act.Run(c, root: @out, workers: 2));
                Eq("the vanished source fails", r?.Failed, 1);
                Analyse(c);
                var r2 = OrNull(() => Act.Run(c, root: @out, workers: 2));
                Eq("after a rescan it is not counted as a library file", r2?.OnlyCopies, 0);
                Eq("one file in the library, one row for it", c.ScalarInt("SELECT COUNT(*) FROM output WHERE state='verified';"), 1);
            }
            finally { Remove(dir, c); }
        }

        // 6. a set-aside copy whose original then goes is put back under its plain name
        {
            if (Fresh("pm-r4", "aside") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteScene(Paths.Join(src, "big.jpg"), seed: 441, side: 480, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12");
                WriteScene(Paths.Join(src, "small.jpg"), seed: 441, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12");
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, workers: 2));
                var big = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("big.jpg")}';");
                var small = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("small.jpg")}';");
                Pipeline.Keep(c, small, siblings: new List<int> { big, small }); Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
                Act.Prepare(c, root: Act.CanonicalRoot(@out));
                Check("the old copy is set aside", Files(@out).Any(x => x.Contains(Act.RetiredMarker)));
                RemoveFile(Paths.Join(src, "big.jpg"));
                Analyse(c);
                var r = OrNull(() => Act.Run(c, root: @out, workers: 2));
                EqSeq("no file keeps the internal name", Files(@out).Where(x => x.Contains(Act.RetiredMarker)), new List<string>());
                Eq("the set-aside copy is now an only copy", r?.OnlyCopies, 1);
            }
            finally { Remove(dir, c); }
        }

        // 8. a copy that cannot be set aside keeps its record
        {
            if (Fresh("pm-r4", "stuck") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            var month = Paths.Join(@out, "2021", "05");
            try
            {
                WriteScene(Paths.Join(src, "big.jpg"), seed: 451, side: 480, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12");
                WriteScene(Paths.Join(src, "small.jpg"), seed: 451, side: 360, quality: 0.9, subjectAt: 0.5, exifDate: "2021:05:01 10:11:12");
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, workers: 2));
                var big = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("big.jpg")}';");
                var small = c.ScalarInt($"SELECT id FROM file WHERE path LIKE '{Under("small.jpg")}';");
                Pipeline.Keep(c, small, siblings: new List<int> { big, small }); Quietly(() => Pipeline.Cluster(c, radius: 4)); Quietly(() => Pipeline.Resolve(c));
                Lock(month, "read");
                Act.Prepare(c, root: Act.CanonicalRoot(@out));
                Eq("the rename fails, so the row stays as it was",
                   c.ScalarText($"SELECT state || ' ' || target FROM output WHERE file_id = {big};"), "verified 2021/05/20210501_101112.jpg");
                Act.Settle(c, root: Act.CanonicalRoot(@out));
                Eq("and settling does not forget it", c.ScalarInt($"SELECT COUNT(*) FROM output WHERE file_id = {big};"), 1);
            }
            finally { Lock(month, "open"); Remove(dir, c); }
        }

        // 9. a destination inside a source is refused before any other question
        {
            if (Fresh("pm-r4", "order") is not var (dir, src, @out, c)) { Check("opens", false); return; }
            try
            {
                WriteJPEG(Paths.Join(src, "a.jpg"), seed: 461, side: 240, exifDate: "2022:03:01 09:00:00");
                Analyse(c);
                Quietly(() => Act.Run(c, root: @out, workers: 2));
                var inside = false;
                try { Act.Check(c, root: Act.CanonicalRoot(Paths.Join(src, "lib"))); }
                catch (Act.Refusal.InsideSource) { inside = true; } catch { }
                Check("inside a source, not 'start a new library here'", inside);
            }
            finally { Remove(dir, c); }
        }

        // one folder, two photographs each with an extra copy: one group's button
        // moves only its own extra, and putting back returns only that one
        {
            if (Fresh("pm-r4", "group-trash") is not var (dir, src, _, c)) { Check("opens", false); return; }
            try
            {
                WriteJPEG(Paths.Join(src, "a.jpg"), seed: 471, side: 240, exifDate: "2022:03:01 09:00:00");
                WriteJPEG(Paths.Join(src, "b.jpg"), seed: 472, side: 240, exifDate: "2022:03:02 09:00:00");
                Quietly(() => File.Copy(Paths.Join(src, "a.jpg"), Paths.Join(src, "a copy.jpg")));
                Quietly(() => File.Copy(Paths.Join(src, "b.jpg"), Paths.Join(src, "b copy.jpg")));
                Analyse(c);
                var bin = Paths.Join(dir, "bin");
                Quietly(() => Directory.CreateDirectory(bin));
                Func<string, string> toBin = u =>
                {
                    var d = Paths.Join(bin, Guid.NewGuid().ToString().ToUpperInvariant() + "-" + Paths.FileName(u)); File.Move(u, d); return d;
                };
                Eq("a single folder's duplicates are found", Tidy.PlanValue(c).Candidates.Count, 2);
                var aGroup = c.ScalarInt($"SELECT cluster_id FROM member m JOIN file f ON f.id = m.file_id WHERE f.path LIKE '{Under("a.jpg")}';");
                var aExtras = new HashSet<int>(Tidy.PlanValue(c).Candidates.Select(x => x.FileID).Where(id =>
                    c.ScalarInt($"SELECT cluster_id FROM member WHERE file_id = {id};") == aGroup));
                var first = Tidy.Run(c, only: aExtras, trash: toBin, trashFolder: _ => bin);
                var second = Tidy.Run(c, trash: toBin, trashFolder: _ => bin);
                Eq("one group's button moves its one extra", first.Moved, 1);
                Eq("the other goes with the button for all", second.Moved, 1);
                Eq("one copy of each photograph stays", Files(src).Count, 2);
                Check("one of them a's", Files(src).Any(x => x.StartsWith("a", StringComparison.Ordinal)) && Files(src).Any(x => x.StartsWith("b", StringComparison.Ordinal)));
                var back = Tidy.Restore(c, only: new HashSet<int>(second.MovedIDs), trashFolder: _ => bin);
                Eq("undoing the last puts back only what it moved", back.Restored, 1);
                Eq("so b's extra is back and a's is still in the Trash",
                   Files(src).Count(x => x.StartsWith("b", StringComparison.Ordinal)) + Files(src).Count(x => x.StartsWith("a", StringComparison.Ordinal)) * 10, 12);
            }
            finally { Remove(dir, c); }
        }

        // 10. a value holding "{0}" is shown as it is
        Eq("filled in one pass", Lang.Fill("{0} and {1}", new[] { "trip {1}.jpg", "b" }), "trip {1}.jpg and b");
        var name = "trip {0}.jpg";
        Eq("in English too", L($"{name}: could not be moved: {"busy"}"), "trip {0}.jpg: could not be moved: busy");
    }

    // ---------------------------------------------------------------- lang

    /// The Chinese option: English is untouched, Chinese fills values where the
    /// translation places them, and stored English values are shown translated.
    public static void TestLang()
    {
        Console.WriteLine("lang");
        int n = 3; var name = "IMG_1.jpg";
        Lang.Chinese = false;
        Eq("English is the sentence as written", L($"Moved {n} photo{(n == 1 ? "" : "s")} into {name}"),
           "Moved 3 photos into IMG_1.jpg");
        Eq("English key replaces each value by its place", Ls($"Moved {n} photo{(n == 1 ? "" : "s")}").Key, "Moved {0} photo{1}");
        Eq("English stored value shown as stored", Ldyn("kept: you chose this copy"), "kept: you chose this copy");

        // the Windows table, copied beside the test program
        var url = Path.Combine(AppContext.BaseDirectory, "zh-Hans.json");
        var t = Lang.Load(url);
        Check("the Chinese table loads", t.Strings.Count > 600, $"{t.Strings.Count}");
        var saved = (Lang.Table, Lang.Dynamic);
        Lang.Table = t.Strings; Lang.Dynamic = Lang.Compile(t.Dynamic);
        Lang.Chinese = true;
        try
        {
            var moved = L($"Moved {n} photo{(n == 1 ? "" : "s")} into {name}");
            Check("Chinese keeps the count and the name", moved.Contains('3') && moved.Contains("IMG_1.jpg") && !moved.Contains("Moved"), moved);
            Check("Chinese leaves out the English plural", !moved.Contains("photos"), moved);
            Eq("a sentence with no translation stays English", L($"No such sentence {n}"), "No such sentence 3");
            Eq("a stored reason is translated", Ldyn("kept: you chose this copy"), "保留：你选择了这个副本");
            Eq("a stored reason with values is translated", Ldyn("kept: 4032×3024, 2210 KB — most pixels in this group"),
               "保留：4032×3024，2210 KB——这一组中像素最多");
            Eq("a stored place source with a number", Ldyn("nearest fix, 12 min"), "最近的定位，相隔 12 分钟");
            Eq("an unknown stored value is shown as it is", Ldyn("something new"), "something new");
            Eq("dates read the Chinese way", Pretty("2023:07:03 17:19:00"), "2023年7月3日 17:19");
            Eq("the day alone", PrettyDay("2023:07:03 17:19:00"), "2023年7月3日");
            // switching takes effect at once, with no restart
            // (the Mac keeps the choice in its user defaults; Windows in Lang.SettingsFile)
            {
                string? before = null;
                try { if (File.Exists(Lang.SettingsFile)) before = File.ReadAllText(Lang.SettingsFile); } catch { }
                try
                {
                    Check("switching to English changes the screen", Lang.Set(Lang.Choice.En));
                    Eq("and the next sentence is English", L($"Moved {n} photo{(n == 1 ? "" : "s")} into {name}"), "Moved 3 photos into IMG_1.jpg");
                    Eq("dates too", Pretty("2023:07:03 17:19:00").Contains('年'), false);
                    Check("choosing it again changes nothing", !Lang.Set(Lang.Choice.En));
                    Check("switching back to Chinese changes the screen", Lang.Set(Lang.Choice.ZhHans));
                    Check("and the next sentence is Chinese", !L($"Moved {n} photo{(n == 1 ? "" : "s")} into {name}").Contains("Moved"));
                    Eq("the choice is remembered", Lang.ChoiceValue, Lang.Choice.ZhHans);
                }
                finally
                {
                    try { if (before != null) File.WriteAllText(Lang.SettingsFile, before); else if (File.Exists(Lang.SettingsFile)) File.Delete(Lang.SettingsFile); } catch { }
                    Lang.Chinese = true;
                }
            }
        }
        finally { Lang.Chinese = false; Lang.Table = saved.Item1; Lang.Dynamic = saved.Item2; }
        // every placeholder a translation uses is one the English sentence has
        var bad = new List<string>();
        var re = new Regex(@"\{\d+\}", RegexOptions.CultureInvariant);
        List<string> Marks(string x) => re.Matches(x).Select(m => m.Value).ToList();
        foreach (var (k, v) in t.Strings)
        {
            var want = new HashSet<string>(Marks(k)); var got = Marks(v);
            if (!new HashSet<string>(got).IsSubsetOf(want) || new HashSet<string>(got).Count != got.Count) bad.Add(k);
        }
        Check("translations use only their sentence's placeholders, once", bad.Count == 0, string.Join(" | ", bad.Take(3)));
    }
}
