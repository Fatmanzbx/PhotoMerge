using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PhotoMerge;

/// Write a clean, merged copy of the library (ROADMAP v1.1). The originals are
/// never touched; the output is a new tree:
///
///     YYYY/MM/YYYYMMDD_HHMMSS.ext        one file per photograph, the kept copy
///     YYYY/MM/YYYYMMDD_HHMMSS_2.ext      a second photograph in the same second
///     YYYY/MM/YYYYMMDD_HHMMSS.mov        a Live Photo's clip, beside its still
///     Undated/<original name>            nothing to date it by
///
/// Safety, from PLAN §9:
///  - every file is written under a temporary name, **verified**, and only then
///    renamed into place; a rename never overwrites anything;
///  - verification re-reads the written file and requires the *same decoded
///    pixels* as the source (for a video: the same duration and sampled frames) —
///    the same definition of identity the grouping itself used;
///  - the manifest (`output`) is written as it goes, so a crash leaves a state
///    that can be resumed or undone, and undo deletes only files that are still
///    byte-for-byte what was written.
///
/// **Moving instead of copying.** A copy of a whole library needs the library's size
/// again, and a nearly full disk has no such room. In move mode the clean library is
/// built *out of* the originals, so the space in use stays about level:
///  - the extra copies go first — that is the space the merge recovers;
///  - a kept file that needs nothing written into it is renamed into place, which
///    costs nothing on the same disk;
///  - one that needs a date or a place is written and verified as above, and only
///    then is its original removed — to the Recycle Bin, or for good, as the person chose;
///  - nothing is ever taken out of an Apple Photos library.
/// Every step is recorded before it is taken, so a run that stops can be continued.
public static class Act
{
    /// How an original leaves once its clean copy is verified.
    [JsonConverter(typeof(JsonStringEnumConverter<Removal>))]
    public enum Removal
    {
        [JsonStringEnumMemberName("trash")] Trash,
        [JsonStringEnumMemberName("delete")] Delete,
    }

    public static string RawValue(this Removal r) => r == Removal.Delete ? "delete" : "trash";
    public static Removal? RemovalFrom(string? s) => s switch { "trash" => Removal.Trash, "delete" => Removal.Delete, _ => null };

    public sealed record Mode
    {
        /// Build the clean library out of the originals rather than beside them.
        [JsonPropertyName("move")]
        public bool Move { get; set; } = false;
        [JsonPropertyName("removal")]
        public Removal Removal { get; set; } = Removal.Trash;
        /// Also remove extras that only look the same — resized, re-compressed, or
        /// carrying a date their kept copy lacks. Off until the person says so:
        /// without it only extras with the same bytes, or every pixel the same, go.
        [JsonPropertyName("lookAlikes")]
        public bool LookAlikes { get; set; } = false;
        /// A fresh value each time: Swift's `static let copy` is a value, never shared.
        public static Mode Copy => new();
    }

    // MARK: options

    public sealed record Options
    {
        /// Write worked-out places into files that have none. Measured places are
        /// already in the file and are never overwritten.
        [JsonPropertyName("writePlaces")]
        public bool WritePlaces { get; set; } = true;
        /// Write worked-out timezones. A zone read from the file is always written.
        [JsonPropertyName("writeInferredZones")]
        public bool WriteInferredZones { get; set; } = true;
    }

    // MARK: plan

    public sealed record Item
    {
        public int ClusterID { get; init; }
        public int FileID { get; init; }
        public string Role { get; init; } = "";          // canonical | companion
        public string Source { get; init; } = "";
        public string Target { get; init; } = "";        // relative to the output root, with "/"
    }

    private sealed record PlanRow(int Cid, int Fid, string Role, string Path, string? Mime, string? Local, string TimeSource);

    /// Choose a target for every kept copy and companion. Deterministic: the same
    /// catalog always plans the same tree.
    public static List<Item> Plan(Catalog c)
    {
        var rows = new List<PlanRow>();
        using (var st = c.TryPrepare("""
            SELECT m.cluster_id, f.id, m.role, f.path, f.mime, r.local_time, COALESCE(r.time_source,'none')
            FROM member m JOIN file f ON f.id = m.file_id
            LEFT JOIN resolution r ON r.cluster_id = m.cluster_id
            WHERE m.role IN ('canonical','companion')
            ORDER BY r.local_time, m.cluster_id, CASE m.role WHEN 'canonical' THEN 0 ELSE 1 END;
            """))
        {
            if (st != null)
                while (st.Step())
                    rows.Add(new PlanRow(st.Int(0), st.Int(1), st.Text(2) ?? "", st.Text(3) ?? "",
                                         st.Text(4), st.Text(5), st.Text(6) ?? "none"));
        }
        var used = new HashSet<string>();                  // lowercased: APFS and NTFS are usually case-insensitive
        var stemOf = new Dictionary<int, string>();        // a clip shares its still's stem
        var @out = new List<Item>();
        foreach (var r in rows)
        {
            // an extension kept from the original's name must be one Windows can write too
            var ext = SafeName(OutputExtension(r.Path, mime: r.Mime));
            if (!stemOf.TryGetValue(r.Cid, out var stem))
            {
                stem = BaseStem(r.Local, timeSource: r.TimeSource, original: r.Path);
                var n = 1;
                var candidate = stem;
                // a stem is taken if any file already uses it, whatever its extension
                while (used.Contains(candidate.ToLowerInvariant())) { n += 1; candidate = $"{stem}_{n}"; }
                stem = candidate;
                used.Add(stem.ToLowerInvariant());
                stemOf[r.Cid] = stem;
            }
            @out.Add(new Item { ClusterID = r.Cid, FileID = r.Fid, Role = r.Role, Source = r.Path, Target = stem + "." + ext });
        }
        return @out;
    }

    private static readonly HashSet<string> deviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// A name every file system the copy may land on can hold. An undated file keeps
    /// its own name, and a name from a Mac or a phone may use characters Windows
    /// forbids (`< > : " / \ | ? *`), end in a dot or a space, or be a device name.
    /// The same on every platform, so the same catalog plans the same tree anywhere.
    public static string SafeName(string name)
    {
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var ch = chars[i];
            if (ch < 32 || ch == '<' || ch == '>' || ch == ':' || ch == '"' || ch == '/' || ch == '\\'
                || ch == '|' || ch == '?' || ch == '*') chars[i] = '_';
        }
        for (var i = chars.Length - 1; i >= 0 && (chars[i] == '.' || chars[i] == ' '); i--) chars[i] = '_';
        var s = new string(chars);
        var dot = s.IndexOf('.');
        if (deviceNames.Contains(dot < 0 ? s : s[..dot])) s = "_" + s;
        return s;
    }

    public static string BaseStem(string? local, string timeSource, string original)
    {
        // A file date is when a file was copied, not when it was taken; a name built
        // from it would look like a capture time. Such files keep their own names.
        if (local is not {} t || Resolver.Parse(t) is not {} p || timeSource.StartsWith("mtime", StringComparison.Ordinal))
        {
            var name = Paths.DropExt(Paths.FileName(original));
            return "Undated/" + SafeName(name);
        }
        // a time shown in UTC for want of a zone says so in its name
        var z = timeSource.EndsWith("shown in UTC", StringComparison.Ordinal) ? "Z" : "";
        return Fmt.F($"{p.Y:0000}/{p.Mo:00}/{p.Y:0000}{p.Mo:00}{p.D:00}_{p.H:00}{p.Mi:00}{p.Sec:00}{z}");
    }

    private static readonly Dictionary<string, string[]> families = new()
    {
        ["image/jpeg"] = new[] { "jpg", "jpeg" }, ["image/heic"] = new[] { "heic", "heif", "avif" }, ["image/png"] = new[] { "png" },
        ["image/gif"] = new[] { "gif" }, ["image/webp"] = new[] { "webp" },
        ["video/mp4"] = new[] { "mov", "mp4", "m4v", "3gp" },
    };

    /// The file's real type decides, not its name: an HEIC called `.jpg` is written
    /// as `.heic`. A matching original extension is kept, lowercased.
    public static string OutputExtension(string path, string? mime)
    {
        var ext = Paths.Ext(path).ToLowerInvariant();
        // The TIFF container holds most camera RAW formats (NEF, ARW, CR2, ORF, DNG…),
        // each with a name its converters insist on: a RAW keeps its own extension
        // (review finding 6). Only a missing one is normalised.
        // …unless the name claims another format outright: exiftool refuses to write a
        // TIFF called `.jpg`.
        if (mime == "image/tiff")
            return ext.Length == 0 || families.Values.Any(f => f.Contains(ext)) ? "tif" : ext;
        if (mime == null || !families.TryGetValue(mime, out var fam)) return ext.Length == 0 ? "bin" : ext;
        return fam.Contains(ext) ? ext : fam[0] == "mov" ? "mp4" : fam[0];
    }

    // MARK: tags

    /// The metadata to write for one file: the full capture-date set, so that no
    /// reader finds a stale date that outranks EXIF (ROADMAP v1.1), and a place
    /// where the file has none. `ModifyDate` is left alone — it means last modified.
    public static Dictionary<string, string> Tags(bool isVideo, string? local, string? offset, string zoneSource,
                                                  string timeSource, double? lat, double? lon, string placeSource,
                                                  bool fileHasGPS, Options options, string? mime = null)
    {
        var t = new Dictionary<string, string>();
        // GIF has no EXIF; its dates live in XMP alone (review finding 10). WebP can
        // carry EXIF and keeps it (round 2, R8).
        var xmpOnly = mime == "image/gif";
        // A clock shown in UTC for want of a zone is not a local time: write no date.
        if (local != null && !timeSource.EndsWith("shown in UTC", StringComparison.Ordinal)
            && !timeSource.StartsWith("mtime", StringComparison.Ordinal))
        {
            var zoneRead = zoneSource == "tag" || zoneSource.StartsWith("clock + ", StringComparison.Ordinal)
                || zoneSource == "you chose it" || zoneSource == "you corrected it";
            var off = (offset != null && (zoneRead || options.WriteInferredZones)) ? offset : null;
            var d = local.Length <= 10 ? local : local[..10];
            var h = local.Length <= 8 ? local : local[^8..];
            if (isVideo)
            {
                if (off != null)
                {
                    // QuickTime dates are UTC; with the offset given, exiftool converts.
                    t["QuickTime:CreateDate"] = local + off;
                    t["QuickTime:MediaCreateDate"] = local + off;
                    t["Keys:CreationDate"] = local + off;
                }
            }
            else if (xmpOnly)
            {
                t["XMP-xmp:CreateDate"] = local + (off ?? "");
                t["XMP-photoshop:DateCreated"] = local + (off ?? "");
                t["XMP-exif:DateTimeOriginal"] = local + (off ?? "");
            }
            else
            {
                t["EXIF:DateTimeOriginal"] = local;
                t["EXIF:CreateDate"] = local;
                t["XMP-xmp:CreateDate"] = local + (off ?? "");
                t["XMP-photoshop:DateCreated"] = local + (off ?? "");
                t["IPTC:DateCreated"] = d;
                t["IPTC:TimeCreated"] = h + (off ?? "");
                if (off != null)
                {
                    t["EXIF:OffsetTimeOriginal"] = off;
                    t["EXIF:OffsetTimeDigitized"] = off;
                }
            }
        }
        // A place the app worked out is never written on a file dated only by its
        // copy date: there is no moment for it to belong to (review finding 2).
        var placeRead = placeSource == "measured" || placeSource == "sidecar GPS"
            || placeSource.StartsWith("your rule: ", StringComparison.Ordinal) || placeSource == "you entered it" || placeSource == "you confirmed it";
        if (lat is {} la && lon is {} lo && !fileHasGPS && placeSource != "none" && (placeRead || !Resolver.UnreliableTime(timeSource))
            && (options.WritePlaces || placeSource == "measured" || placeSource == "sidecar GPS"
                || placeSource.StartsWith("your rule: ", StringComparison.Ordinal) || placeSource == "you entered it" || placeSource == "you confirmed it"))
        {
            if (isVideo)
            {
                t["Keys:GPSCoordinates"] = Fmt.F($"{la:0.000000}, {lo:0.000000}, 0");
            }
            else if (xmpOnly)
            {
                t["XMP-exif:GPSLatitude"] = Fmt.F($"{Math.Abs(la):0.0000000}{(la >= 0 ? "N" : "S")}");
                t["XMP-exif:GPSLongitude"] = Fmt.F($"{Math.Abs(lo):0.0000000}{(lo >= 0 ? "E" : "W")}");
            }
            else
            {
                t["EXIF:GPSLatitude"] = Fmt.F($"{Math.Abs(la):0.0000000}");
                t["EXIF:GPSLatitudeRef"] = la >= 0 ? "N" : "S";
                t["EXIF:GPSLongitude"] = Fmt.F($"{Math.Abs(lo):0.0000000}");
                t["EXIF:GPSLongitudeRef"] = lo >= 0 ? "E" : "W";
            }
        }
        return t;
    }

    // MARK: run

    /// Swift's `enum Refusal: Error` with associated values: an exception, with one
    /// nested class per case. Unlabelled values are `A`.
    public abstract class Refusal : Exception
    {
        public sealed class InsideSource(string a) : Refusal { public string A { get; } = a; }
        public sealed class ContainsSource(string a) : Refusal { public string A { get; } = a; }
        public sealed class NoWriter : Refusal { }
        public sealed class NoSpace(long need, long free) : Refusal { public long Need { get; } = need; public long Free { get; } = free; }
        public sealed class NotEmpty(string a) : Refusal { public string A { get; } = a; }
        public sealed class OtherLibrary(string a) : Refusal { public string A { get; } = a; }
        public sealed class NoSpaceToMove(long need, long free, bool viaTrash) : Refusal
        {
            public long Need { get; } = need; public long Free { get; } = free; public bool ViaTrash { get; } = viaTrash;
        }

        public string Description => this switch
        {
            OtherLibrary r => L($"This catalog already keeps track of a clean library in {Paths.FileName(r.A)}. Starting another here stops tracking that one: its files stay, but it can no longer be continued or removed from here."),
            NoSpaceToMove n => L($"Not enough space even to move: this needs about {ByteString(n.Need)} free and there is {ByteString(n.Free)}.")
                             + (n.ViaTrash ? L(" Originals sent to the Recycle Bin keep their space until it is emptied — empty the Recycle Bin, or choose to remove originals once their copy is verified.") : L(" Free some space and try again; nothing has been changed.")),
            NoSpace n => L($"Not enough space: this needs about {ByteString(n.Need)} and the destination has ")
                       + L($"{ByteString(n.Free)} free. Choose a larger drive; nothing has been written."),
            InsideSource s => L($"The destination is inside a source ({s.A}). The copy would be read back as more photographs."),
            ContainsSource s => L($"A source ({s.A}) is inside the destination. Choose an empty folder elsewhere."),
            NoWriter => L("exiftool is missing, so dates and places cannot be written losslessly."),
            NotEmpty r => L($"{Paths.FileName(r.A)} already has files in it that PhotoMerge did not write. Choose an empty folder, so the library stays one file per photograph."),
            _ => "",
        };

        public override string Message => Description;
        public override string ToString() => Description;
    }

    public sealed record Report
    {
        public int Planned { get; set; }
        public int Written { get; set; }
        public int AlreadyDone { get; set; }
        public int Failed { get; set; }
        public int OnlyCopies { get; set; }
        public bool Stopped { get; set; }
        /// (source path, why) — unlabelled in Swift.
        public List<(string, string)> Failures { get; set; } = new();
        // move mode
        /// Renamed into place: nothing copied, nothing to remove.
        public int Moved { get; set; }
        /// Originals removed after their written copy was verified.
        public int Released { get; set; }
        public long ReleasedBytes { get; set; }
        /// Originals that could not be removed; they are in both places.
        public int NotReleased { get; set; }
        /// Kept files inside an Apple Photos library: copied, never removed.
        public int LeftInPhotos { get; set; }
        public Tidy.Report Extras { get; set; } = new();
        /// Earlier copies set aside for a replacement that did not arrive.
        public int HeldBack { get; set; }
        /// Look-alikes moved to the folder beside the library for a person to check.
        public int Parked { get; set; }
        public long ParkedBytes { get; set; }
        public string? ParkFolder { get; set; } = null;
    }

    public const string PartialMarker = ".photomerge-partial";
    /// A written copy that a keeper change has replaced waits under this name until
    /// its replacement is verified (audit D9).
    public const string RetiredMarker = ".photomerge-retired";

    public static string RetiredPath(string final)
    {
        var ext = Paths.Ext(final);
        return Paths.DropExt(final) + RetiredMarker + (ext.Length == 0 ? "" : "." + ext);
    }

    /// `20210414_080000.photomerge-partial.mov`: the real extension stays last,
    /// because the decoders identify a container by it — with the marker at the
    /// end they could not open the written video to verify it, and every one failed.
    public static string PartialPath(string final)
    {
        var ext = Paths.Ext(final);
        return Paths.DropExt(final) + PartialMarker + (ext.Length == 0 ? "" : "." + ext);
    }

    /// One spelling of a path, decided by its text alone: no trailing slash, no "."
    /// or "..", nothing that depends on whether the path exists yet.
    /// `standardizedFileURL` strips "/private" only for paths that already exist,
    /// so the first write stored one root and every later write another, and the
    /// manifest matched nothing (review round 2, R2). This is the only function
    /// allowed to spell a root for `output.root`.
    ///
    /// On Windows the result is native: `C:\Photos\Merged`, the drive letter in
    /// capitals, either separator accepted; `\\server\share\Merged` for a share. The
    /// root of a volume (`/`, `C:\`) is the one spelling that ends in a separator.
    public static string CanonicalRoot(string p)
    {
        var sep = Paths.Sep.ToString();
        var prefix = "";
        var rest = p;
        var separators = new[] { '/' };
        if (Platform.IsWindows)
        {
            separators = new[] { '/', '\\' };
            if (p.Length >= 2 && (p[0] == '\\' || p[0] == '/') && (p[1] == '\\' || p[1] == '/'))
            {
                // \\server\share is the volume: ".." never climbs out of it
                var unc = p.Split(separators, StringSplitOptions.RemoveEmptyEntries);
                if (unc.Length >= 2)
                {
                    prefix = "\\\\" + unc[0] + "\\" + unc[1];
                    rest = string.Join("\\", unc.Skip(2));
                }
            }
            else if (p.Length >= 2 && p[1] == ':' && char.IsAsciiLetter(p[0]))
            {
                prefix = char.ToUpperInvariant(p[0]) + ":";
                rest = p[2..];
            }
        }
        var parts = new List<string>();
        foreach (var c in rest.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (c == ".") continue;
            if (c == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(c);
        }
        return prefix + sep + string.Join(sep, parts);
    }

    /// A root, or a source, as a prefix that only paths inside it start with.
    private static string WithSeparator(string dir) =>
        dir.EndsWith(Paths.Sep) ? dir : dir + Paths.Sep;

    /// Two paths are compared here: Windows does not tell `Photos` from `photos`.
    private static StringComparison PathCase =>
        Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// `(a + "/").hasPrefix(b + "/")`: `a` is `b` or lies inside it.
    private static bool AtOrInside(string a, string b) => WithSeparator(a).StartsWith(WithSeparator(b), PathCase);

    /// Where a manifest `target` ("2019/07/x.jpg", always slashed) is on disk.
    private static string OnDisk(string root, string target) =>
        Paths.Join(root, Paths.Sep == '/' ? target : target.Replace('/', Paths.Sep));

    /// A path inside `root` as the manifest stores it: relative, slashed
    /// (Swift's `String(dest.dropFirst(root.count + 1))`).
    private static string Rel(string path, string root) =>
        Paths.Relative(path, root) ?? Paths.Slashed(path[Math.Min(path.Length, WithSeparator(root).Length)..]);

    private static string Quoted(string s) => s.Replace("'", "''");

    /// Swift's `fileExists(atPath:)`: a file or a folder.
    private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// Which file a path names — the same for every spelling of it: another case on a
    /// case-insensitive disk, a symlink, a different normalisation.
    /// (`stat`'s device and inode; on Windows the volume serial number and file index.)
    public static string? FileKey(string p) => Native.Stat(p) is {} s ? $"{s.Dev}:{s.Ino}" : null;

    /// The path with every link in it followed. A path that does not exist yet is
    /// resolved as far as it does, and the rest appended.
    public static string Resolved(string p)
    {
        var cur = p;
        var rest = new List<string>();
        while (cur != "/" && cur.Length > 0)
        {
            if (Native.RealPath(cur) is {} r)
            {
                rest.Reverse();
                return CanonicalRoot(rest.Count == 0 ? r : Paths.Join(r, rest.ToArray()));
            }
            rest.Add(Paths.FileName(cur));
            var up = Paths.Dir(cur);
            if (up == cur) break;
            cur = up;
        }
        return CanonicalRoot(p);
    }

    /// The path and every folder above it, nearest first.
    public static List<string> Ancestors(string p)
    {
        var @out = new List<string>();
        var cur = p;
        while (true)
        {
            @out.Add(cur);
            var up = Paths.Dir(cur);
            if (up == cur || up.Length == 0) break;
            cur = up;
        }
        return @out;
    }

    /// The destination may be neither inside a source nor contain one — and may not
    /// already hold files the manifest knows nothing about: after Clear, a write into
    /// the last destination would put a `_2` beside every file (review round 2, R6).
    /// Inside and containing are decided by which folders the paths *are*, not how
    /// they are spelled: `/Photos/out` typed as `/photos/out`, or reached through a
    /// link, passed a comparison of text and was read back as new photographs (audit R6).
    /// One catalog tracks one clean library: a second destination is refused until
    /// the person says the first is to be let go (`replacing`), instead of its
    /// manifest being wiped without a word (audit D10).
    public static void Check(Catalog c, string root, bool replacing = false)
    {
        var known = c.ScalarInt($"SELECT COUNT(*) FROM output WHERE root = '{Quoted(root)}';");
        if (known == 0 && HoldsFiles(root)) throw new Refusal.NotEmpty(root);
        // Both sides are followed through every link first: a link whose target lies
        // deeper inside a source has no folder of the source among its textual
        // ancestors, and passed (review 3, 2 — the next move then read the library back
        // as originals and removed it).
        var real = Resolved(root);
        var above = new HashSet<string>(Ancestors(root).Concat(Ancestors(real)).Select(FileKey).Where(k => k != null).Select(k => k!));
        var own = FileKey(root);
        using (var st = c.TryPrepare("SELECT path FROM source;"))
        {
            while (st != null && st.Step())
            {
                var s = CanonicalRoot(st.Text(0) ?? "");
                var rs = Resolved(s);
                foreach (var (r, src) in new[] { (root, s), (real, rs) })
                {
                    if (AtOrInside(r, src)) throw new Refusal.InsideSource(WithSeparator(s));
                    if (AtOrInside(src, r)) throw new Refusal.ContainsSource(WithSeparator(s));
                }
                if (FileKey(s) is {} k && above.Contains(k)) throw new Refusal.InsideSource(WithSeparator(s));
                if (own != null && Ancestors(s).Concat(Ancestors(rs)).Any(a => FileKey(a) == own)) throw new Refusal.ContainsSource(WithSeparator(s));
            }
        }
        // asked last: a folder that would be refused anyway is not offered as a new
        // library first (second review, 9)
        if (!replacing && OtherLibrary(c, root: root) is {} other) throw new Refusal.OtherLibrary(other);
    }

    /// A name a person does not see: `.DS_Store` on a Mac, `desktop.ini` on Windows.
    private static bool IsHidden(FileSystemInfo e) =>
        e.Name.StartsWith('.') || (Platform.IsWindows && (e.Attributes & FileAttributes.Hidden) != 0);

    /// Does the folder hold any file a person would see? Empty folders do not count:
    /// an Undo that was interrupted leaves the year folders it had emptied, and the
    /// next save into the same place was refused as "not empty".
    public static bool HoldsFiles(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        try { var d = new DirectoryInfo(root); if (!d.Exists) return false; pending.Push(d); } catch { return false; }
        while (pending.Count > 0)
        {
            IEnumerable<FileSystemInfo> entries;
            try { entries = pending.Pop().EnumerateFileSystemInfos().ToList(); } catch { continue; }
            foreach (var e in entries)
            {
                if (IsHidden(e)) continue;
                // a link is not followed: it counts as a file, as on the Mac
                if (e is DirectoryInfo sub && (e.Attributes & FileAttributes.ReparsePoint) == 0) pending.Push(sub);
                else return true;
            }
        }
        return false;
    }

    /// Another destination this catalog has written files to, if any.
    public static string? OtherLibrary(Catalog c, string root)
    {
        using var st = c.TryPrepare("SELECT root FROM output WHERE root != ? AND state IN ('verified','committing','retiring') LIMIT 1;");
        if (st == null) return null;
        st.Bind(1, root);
        return st.Step() ? st.Text(0) : null;
    }

    /// Stop tracking every library but `root`. No file is touched.
    public static void ForgetOtherLibraries(Catalog c, string root)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM output WHERE root != ?;");
            st.Bind(1, root).Done();
        });
    }

    // MARK: jobs

    /// One file to write, with everything needed to decide what goes into it.
    public sealed record Job(int FileID, string Source, string Target, bool IsVideo,
                             string? Pixel, string? Sha, byte[]? Frames, double? Duration,
                             bool FileHasGPS, string? Mime,
                             string? Local, string? Offset, string ZoneSource, string TimeSource,
                             double? Lat, double? Lon, string PlaceSource, double? Instant,
                             long Size)
    {
        /// The camera named by another copy in the group, when this file names none.
        public (string? Make, string? Model)? Camera { get; init; } = null;

        /// An image that could not be decoded is copied as-is: with no pixels to
        /// compare against, a written copy could not be verified.
        public Dictionary<string, string> Tags(Options options)
        {
            var decodable = IsVideo ? (Duration != null) : (Pixel != null);
            if (!decodable) return new();
            var t = Act.Tags(isVideo: IsVideo, local: Local, offset: Offset, zoneSource: ZoneSource,
                             timeSource: TimeSource, lat: Lat, lon: Lon, placeSource: PlaceSource,
                             fileHasGPS: FileHasGPS, options: options, mime: Mime);
            // Date and place come from every copy of the photograph; so does the camera's
            // name, when the kept copy lost it and a discarded one still has it.
            if (!IsVideo && Mime != "image/gif" && Camera is {} camera)
            {
                if (camera.Make is { Length: > 0 } make) t["EXIF:Make"] = make;
                if (camera.Model is { Length: > 0 } model) t["EXIF:Model"] = model;
            }
            return t;
        }
    }

    /// `cluster` is the SQL expression for the row's cluster id.
    private static string JobColumns(string cluster) => $"""
        f.kind, f.pixel_hash, f.sha256, f.frames, f.duration, f.lat IS NOT NULL, r.local_time, r.utc_offset,
        COALESCE(r.zone_source,'none'), COALESCE(r.time_source,'none'), r.lat, r.lon,
        COALESCE(r.place_source,'none'), r.instant, f.mime, f.size,
        f.make IS NULL AND f.model IS NULL,
        (SELECT d.make FROM member dm JOIN file d ON d.id = dm.file_id
          WHERE dm.cluster_id = {cluster} AND dm.role != 'companion' AND (d.make IS NOT NULL OR d.model IS NOT NULL) ORDER BY d.id LIMIT 1),
        (SELECT d.model FROM member dm JOIN file d ON d.id = dm.file_id
          WHERE dm.cluster_id = {cluster} AND dm.role != 'companion' AND (d.make IS NOT NULL OR d.model IS NOT NULL) ORDER BY d.id LIMIT 1)
        """;

    /// `sql` selects file id, source path and target, then `JobColumns`.
    private static List<Job> Jobs(Catalog c, string sql, Action<Statement>? bind = null)
    {
        var @out = new List<Job>();
        using var st = c.TryPrepare(sql);
        if (st == null) return @out;
        bind?.Invoke(st);
        while (st.Step())
        {
            @out.Add(new Job(FileID: st.Int(0), Source: st.Text(1) ?? "", Target: st.Text(2) ?? "",
                             IsVideo: st.Text(3) == "video", Pixel: st.Text(4), Sha: st.Text(5),
                             Frames: st.Blob(6), Duration: st.DoubleOrNull(7),
                             FileHasGPS: st.Int(8) != 0, Mime: st.Text(17), Local: st.Text(9), Offset: st.Text(10),
                             ZoneSource: st.Text(11) ?? "none", TimeSource: st.Text(12) ?? "none",
                             Lat: st.DoubleOrNull(13), Lon: st.DoubleOrNull(14),
                             PlaceSource: st.Text(15) ?? "none", Instant: st.DoubleOrNull(16),
                             Size: st.Long(18))
            {
                Camera = st.Int(19) != 0 && (st.Text(20) != null || st.Text(21) != null) ? (st.Text(20), st.Text(21)) : null,
            });
        }
        return @out;
    }

    /// Space still needed at the destination, and space free there.
    ///
    /// Copying: every file gets new metadata, so exiftool writes each one in full —
    /// a clone saves nothing once a file is rewritten. A 2% margin plus 1 GB
    /// for the volume itself.
    ///
    /// Moving: a file renamed on its own disk needs nothing. One that must be
    /// rewritten exists twice only until it is verified — so the need is the largest
    /// such file per worker when originals are removed outright, and all of them
    /// when they go to the Recycle Bin, which gives no space back until it is emptied.
    /// A file coming from another disk, or one that stays behind in a Photos
    /// library, needs its full size here either way.
    public static (long Need, long Free) Space(Catalog c, string root, Options? options = null, Mode? mode = null,
                                               int workers = 1)
    {
        var opts = options ?? new Options();
        var m = mode ?? Mode.Copy;
        var r = Quoted(root);
        var probe = root;
        while (!Exists(probe))
        {
            var up = Paths.Dir(probe);
            if (up.Length == 0 || up == probe) break;
            probe = up;
        }
        // What this user may use now (a quota counts): a long write should not
        // depend on the system reclaiming space in time. Unknown is "enough", as on the Mac.
        var free = long.MaxValue;
        try { free = new DriveInfo(probe).AvailableFreeSpace; } catch { }

        if (!m.Move)
        {
            var remaining = c.ScalarLong($"""
                SELECT COALESCE(SUM(f.size),0) FROM member m JOIN file f ON f.id = m.file_id
                WHERE m.role IN ('canonical','companion')
                  AND f.id NOT IN (SELECT file_id FROM output WHERE state='verified' AND root='{r}');
                """);
            return (remaining > 0 ? remaining + remaining / 50 + 1_000_000_000 : 0, free);
        }
        var here = Native.Stat(probe)?.Dev;
        var pending = Jobs(c, $"""
            SELECT f.id, f.path, '', {JobColumns("m.cluster_id")}
            FROM member m JOIN file f ON f.id = m.file_id LEFT JOIN resolution r ON r.cluster_id = m.cluster_id
            WHERE m.role IN ('canonical','companion')
              AND f.id NOT IN (SELECT file_id FROM output WHERE state='verified' AND root='{r}');
            """);
        long sum = 0, largest = 0;
        foreach (var j in pending)
        {
            var sameDisk = here != null && Native.Stat(j.Source)?.Dev == here;
            if (!sameDisk || Tidy.IsInsidePhotosLibrary(j.Source)) { sum += j.Size; continue; }
            if (j.Tags(opts).Count == 0) continue;                     // a rename
            if (m.Removal == Removal.Trash) sum += j.Size;
            largest = Math.Max(largest, j.Size);
        }
        // While a file is rewritten its copy and exiftool's own temporary file are both on
        // disk beside the original: twice its size at once. Sent to the Recycle Bin, the copy
        // stays (counted in `sum`) and only exiftool's file is extra (second review, 3).
        var need = sum + largest * (m.Removal == Removal.Trash ? 1 : 2) * Math.Max(1, workers);
        return (need > 0 ? need + need / 50 + 500_000_000 : 0, free);
    }

    /// Plan (or re-plan) into the manifest: verified rows stand; everything else is
    /// replaced by the current plan, so a regroup since the last run is honoured.
    /// First, finish what a crash interrupted: a file moved into place but not yet
    /// recorded is recognised by its hash, and half-written files are swept away.
    public static void Prepare(Catalog c, string root)
    {
        Reconcile(c, root: root);
        Retire(c, root: root);
        var items = Plan(c);
        c.TryTransaction(() =>
        {
            // Another library's written files are never dropped from here: `Check`
            // refuses a second destination until the person lets the first go.
            using (var del = c.Prepare("""
                DELETE FROM output WHERE (root = ? AND state NOT IN ('verified','retiring'))
                                      OR (root != ? AND state NOT IN ('verified','committing','retiring'));
                """))
            {
                del.Bind(1, root).Bind(2, root).Done();
            }
            using (var st = c.Prepare("""
                INSERT OR IGNORE INTO output(file_id, cluster_id, role, source, target, root, state)
                VALUES(?,?,?,?,?,?,'planned');
                """))
            {
                foreach (var i in items)
                {
                    st.Bind(1, i.FileID).Bind(2, i.ClusterID).Bind(3, i.Role).Bind(4, i.Source)
                      .Bind(5, i.Target).Bind(6, root).Done();
                    st.Reset();
                }
            }
            // the content the row is about, so a rescan can find its file again
            c.Run("UPDATE output SET source_sha = (SELECT sha256 FROM file WHERE file.id = output.file_id) WHERE source_sha IS NULL;");
        });
    }

    /// Remove one of this app's own written files. A copy keeps its original's
    /// read-only flag, and Windows will not delete a file that carries it.
    private static void Remove(string path)
    {
        try { File.Delete(path); return; } catch { }
        try
        {
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
        catch { }
    }

    /// Swift's `try FileManager.default.removeItem(atPath:)`: throws when the file is
    /// not there or will not go. A read-only flag is no reason to refuse, as on the Mac.
    private static void RemoveOrThrow(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(null, path);
        try { File.Delete(path); }
        catch (UnauthorizedAccessException)
        {
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
    }

    /// A written file is removed only while the original it was made from is still on
    /// disk. Everything in this file that deletes from the clean library asks this
    /// first: after a move, or once a card has been wiped, the written copy is the
    /// photograph.
    /// "Still on disk" means the same content at that path, not merely a file there:
    /// cameras reuse names, and after a move a new IMG_0001.JPG at the old path was
    /// taken for the original — and the only copy of the old one deleted (review 3, 1).
    public static bool OriginalExists(string source, string? sha)
    {
        if (source.Length == 0 || sha == null || !File.Exists(source)) return false;
        return Extractor.ShaOfFile(source) == sha;
    }

    /// Keep a row whose original is gone as an only copy: under a negative id, so the
    /// file id can be given to another file without the two being confused.
    private static void KeepAsOnlyCopy(Catalog c, int id)
    {
        if (id <= 0) return;
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("UPDATE output SET state = 'verified', file_id = (SELECT MIN(MIN(file_id), 0) - 1 FROM output) WHERE file_id = ?;");
            st.Bind(1, id).Done();
        });
    }

    /// A verified row stands only while its file is still the copy to keep. After a
    /// keeper change or a regroup the old canonical would otherwise stay on disk and
    /// the new one be written beside it as `_2` (review finding 3). Such a file is
    /// set aside under `.photomerge-retired`, which frees its name, and is removed by
    /// `Settle` only once its replacement has been written and verified — before
    /// this it was deleted first, and a failed write left the photograph out of the
    /// library (audit D9). A file changed since it was written is left alone and its
    /// row goes, so it is never counted. A file is never removed because its original
    /// has gone: that is not a keeper change.
    public static void Retire(Catalog c, string root)
    {
        // A row whose file id or path no longer matches — a rescan gave the file a new
        // id, a source was renamed — is re-attached to the file that now carries the
        // same content, so the copy already written stays accounted for (review round
        // 2, R3).
        var moved = new List<(int, string?, string, string)>();
        using (var st = c.TryPrepare("""
            SELECT o.file_id, o.source_sha, o.state, o.target FROM output o
            WHERE o.root = ?
              AND NOT EXISTS (SELECT 1 FROM file f WHERE f.id = o.file_id AND f.path = o.source
                              AND (o.source_sha IS NULL OR f.sha256 IS NULL OR f.sha256 = o.source_sha));
            """))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) moved.Add((st.Int(0), st.Text(1), st.Text(2) ?? "", st.Text(3) ?? ""));
            }
        }
        foreach (var (id, sha, state, target) in moved)
        {
            int? newID = null;
            string? newPath = null;
            if (sha != null)
            {
                using var st = c.TryPrepare("""
                    SELECT f.id, f.path FROM file f WHERE f.sha256 = ?
                      AND NOT EXISTS (SELECT 1 FROM output o WHERE o.file_id = f.id) ORDER BY f.id LIMIT 1;
                    """);
                if (st != null)
                {
                    st.Bind(1, sha);
                    if (st.Step()) { newID = st.Int(0); newPath = st.Text(1); }
                }
            }
            if (newID != null && newPath != null)
            {
                c.TryTransaction(() =>
                {
                    using var st = c.Prepare("UPDATE output SET file_id = ?, source = ? WHERE file_id = ?;");
                    st.Bind(1, newID).Bind(2, newPath).Bind(3, id).Done();
                });
            }
            else if (state == "verified" || state == "committing")
            {
                // The original is no longer in the catalog — deleted to free a card, moved
                // into this library, on a drive that is away, in a folder that could not
                // be read. The copy written here may now be the only one: it is never
                // removed (audit D1; this branch used to delete the file).
                KeepAsOnlyCopy(c, id);
            }
            else if (state == "retiring")
            {
                // set aside, and now the only copy: back under a plain name first, or it
                // stayed in the library as `.photomerge-retired` for good (second review, 6)
                if (Unretire(c, root: root, id: id, target: target)) KeepAsOnlyCopy(c, id);
            }
            else
            {
                // planned or failed: nothing was written, so there is nothing to keep —
                // kept, it was counted as a library file with no file behind it (second review, 4)
                Forget(c, id);
            }
        }
        // A copy set aside whose file is the one to keep again — the person changed
        // their mind, or the run that would have replaced it was stopped: it goes back
        // under a plain name. Left as it was, it could never be written again and the
        // photograph had no visible file (review 3, 6).
        var again = new List<(int, string)>();
        using (var st = c.TryPrepare("""
            SELECT o.file_id, o.target FROM output o
            WHERE o.root = ? AND o.state = 'retiring'
              AND EXISTS (SELECT 1 FROM member m WHERE m.file_id = o.file_id AND m.role IN ('canonical','companion'));
            """))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) again.Add((st.Int(0), st.Text(1) ?? ""));
            }
        }
        foreach (var (id, target) in again) Unretire(c, root: root, id: id, target: target);

        var stale = new List<(int, string, string?, string, string?)>();
        using (var st = c.TryPrepare("""
            SELECT o.file_id, o.target, o.written_sha, o.source, o.source_sha FROM output o
            WHERE o.root = ? AND o.state = 'verified' AND o.file_id > 0
              AND NOT EXISTS (SELECT 1 FROM member m WHERE m.file_id = o.file_id AND m.role IN ('canonical','companion'));
            """))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) stale.Add((st.Int(0), st.Text(1) ?? "", st.Text(2), st.Text(3) ?? "", st.Text(4)));
            }
        }
        foreach (var (id, target, sha, source, sourceSha) in stale)
        {
            var path = OnDisk(root, target);
            if (!(Exists(path) && sha != null && Extractor.ShaOfFile(path) == sha))
            {
                Forget(c, id); continue;                       // gone, or changed since: not ours to manage
            }
            if (!OriginalExists(source, sha: sourceSha)) { KeepAsOnlyCopy(c, id); continue; }
            var aside = RetiredPath(path);
            var k = 2;
            while (Exists(aside))
            {
                aside = RetiredPath(path).Replace(RetiredMarker, RetiredMarker + $"-{k}", StringComparison.Ordinal); k += 1;
            }
            // recorded first: a crash between the two leaves a row `Reconcile` can finish
            SetState(c, id, "retiring", target: Rel(aside, root));
            // not set aside after all: it stays what it was, under its own name — `Settle`
            // would otherwise find nothing at the new name and forget a file still in the
            // library (second review, 8)
            try { File.Move(path, aside, overwrite: false); }
            catch { SetState(c, id, "verified", target: target); }
        }
    }

    /// The name a set-aside copy had before: `x.photomerge-retired.jpg` and
    /// `x.photomerge-retired-2.jpg` were both `x.jpg`.
    public static string PlainName(string aside) =>
        Regex.Replace(aside, @"\.photomerge-retired(-\d+)?", "", RegexOptions.CultureInvariant);

    /// Put a set-aside copy back under a plain, free name and count it as written.
    private static bool Unretire(Catalog c, string root, int id, string target)
    {
        var aside = OnDisk(root, target);
        if (!Exists(aside)) { Forget(c, id); return false; }
        var plain = PlainName(aside);
        var dest = plain;
        var k = 2;
        while (Exists(dest))
        {
            dest = Paths.DropExt(plain) + $"_{k}." + Paths.Ext(plain); k += 1;
        }
        if (Native.RenameExcl(aside, dest).How != Native.Renamed.Done) return false;
        SetState(c, id, "verified", target: Rel(dest, root));
        return true;
    }

    /// After a run: a copy set aside goes once the photograph it held has a verified
    /// file in the library again, it is still exactly as written, and its original is
    /// still on disk. Otherwise it waits — it is still a copy of the photograph.
    public static int Settle(Catalog c, string root)
    {
        var rows = new List<(int, string, string?, string, string?)>();
        using (var st = c.TryPrepare("SELECT file_id, target, written_sha, source, source_sha FROM output WHERE root = ? AND state = 'retiring';"))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? "", st.Text(2), st.Text(3) ?? "", st.Text(4)));
            }
        }
        var held = 0;
        foreach (var (id, target, sha, source, sourceSha) in rows)
        {
            var path = OnDisk(root, target);
            if (!Exists(path)) { Forget(c, id); continue; }
            var replaced = false;
            using (var st = c.TryPrepare("""
                SELECT 1 FROM member mine
                JOIN member k ON k.cluster_id = mine.cluster_id AND k.role = 'canonical'
                JOIN output o ON o.file_id = k.file_id AND o.state = 'verified' AND o.root = ?
                WHERE mine.file_id = ? LIMIT 1;
                """))
            {
                if (st != null)
                {
                    st.Bind(1, root).Bind(2, id);
                    replaced = st.Step();
                }
            }
            if (!replaced) { held += 1; continue; }
            if (sha == null || Extractor.ShaOfFile(path) != sha) { Forget(c, id); continue; }   // changed since: the person's now
            // Its original has gone — moved, or deleted: these bytes may exist nowhere
            // else, so the copy stays, under a plain name, as an only copy.
            if (!OriginalExists(source, sha: sourceSha))
            {
                if (Unretire(c, root: root, id: id, target: target)) KeepAsOnlyCopy(c, id);
                continue;
            }
            Remove(path);
            Forget(c, id);
        }
        return held;
    }

    /// Everything under `root` whose path, relative to it, satisfies `match` —
    /// hidden files too, and without following links out of the tree.
    private static List<string> Walk(string root, Func<string, bool> match)
    {
        var found = new List<string>();
        try
        {
            var all = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
            };
            foreach (var p in Directory.EnumerateFileSystemEntries(root, "*", all))
            {
                var rel = p.Length > root.Length ? p[root.Length..] : p;
                if (match(rel)) found.Add(p);
            }
        }
        catch { }
        return found;
    }

    /// A row is marked `committing`, with its final name and hash, before its file is
    /// moved into place. After a crash, such a row whose file is there and matches is
    /// verified; otherwise it is replanned. Without this, a file moved in just before a
    /// crash was written again beside itself as `_2`, and Undo never knew the first.
    public static void Reconcile(Catalog c, string root)
    {
        var rows = new List<(int, string, string?)>();
        using (var st = c.TryPrepare("SELECT file_id, target, written_sha FROM output WHERE root = ? AND state = 'committing';"))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? "", st.Text(2)));
            }
        }
        foreach (var (id, target, sha) in rows)
        {
            var path = OnDisk(root, target);
            // streamed, not read whole: a 4 GB video must be recognised too
            if (Exists(path) && Extractor.ShaOfFile(path) == sha)
                Record(c, id, state: "verified", target: target, sha: sha);
            else
                Record(c, id, state: "planned");
        }
        // a copy recorded as set aside whose rename never happened: finish it
        rows.Clear();
        using (var st = c.TryPrepare("SELECT file_id, target, written_sha FROM output WHERE root = ? AND state = 'retiring';"))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? "", st.Text(2)));
            }
        }
        foreach (var (id, target, sha) in rows)
        {
            var aside = OnDisk(root, target);
            if (Exists(aside)) continue;
            var plain = PlainName(aside);
            if (Exists(plain) && Extractor.ShaOfFile(plain) == sha) { try { File.Move(plain, aside, overwrite: false); } catch { } }
            else Forget(c, id);
        }
        // `.photomerge-partial` is this app's own marker: nothing else makes such a file
        foreach (var p in Walk(root, rel => rel.Contains(PartialMarker, StringComparison.Ordinal)))
        {
            if (Directory.Exists(p)) { try { Directory.Delete(p, true); } catch { } }
            else Remove(p);
        }
    }

    /// Take an original away once its clean copy is verified: to the Recycle Bin,
    /// recorded so it can be put back, or for good.
    private static void Release(Catalog c, string root, string dest, int fileID, string source, string? sha,
                                Removal removal, Func<string, string> trash)
    {
        // Whatever led here, the file about to be removed must not be the written
        // copy itself, nor anything inside the library.
        if (FileKey(source) is {} a && a == FileKey(dest)) throw new Refusal.InsideSource(source);
        if (AtOrInside(Resolved(source), Resolved(root))) throw new Refusal.InsideSource(source);
        switch (removal)
        {
            case Removal.Delete:
                RemoveOrThrow(source);
                break;
            case Removal.Trash:
                Tidy.Note(c, fileID: fileID, sha: sha, original: source, trashPath: "");
                try
                {
                    var went = trash(source);
                    Tidy.Note(c, fileID: fileID, sha: sha, original: source, trashPath: went);
                }
                catch { Tidy.Forget(c, fileID); throw; }
                break;
        }
    }

    /// Swift's `Data? == Data?`.
    private static bool Same(byte[]? a, byte[]? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return a.AsSpan().SequenceEqual(b);
    }

    private static long SizeOf(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    /// Write everything not yet verified. Resumable: stop or crash at any point and
    /// run again; a half-written file is only ever a `.photomerge-partial`.
    ///
    /// `trash` moves a file to the Recycle Bin and says where it went (`Tidy.SystemTrashItem`
    /// unless a test passes its own); `trashFolder` names the bin a file goes to.
    public static Report Run(Catalog c, string root, Options? options = null, Mode? mode = null,
                             bool replacing = false, int workers = 1,
                             Ingest.Stop? stop = null,
                             Func<string, string>? trash = null,
                             Func<string, string?>? trashFolder = null,
                             Action<int, int>? progress = null)
    {
        var givenRoot = root;
        var opts = options ?? new Options();
        var m = mode ?? Mode.Copy;
        var halt = stop ?? new Ingest.Stop();
        var bin = trash ?? Tidy.SystemTrashItem;
        var binFolder = trashFolder ?? Tidy.SystemTrash;
        // One spelling of the root — no trailing slash, no "..": relative paths are
        // cut from it, and the manifest compares it as text (review finding 22).
        root = CanonicalRoot(givenRoot);
        Check(c, root: root, replacing: replacing);
        if (ExifTool.Locate() == null) throw new Refusal.NoWriter();
        var (need, free) = Space(c, root: root, options: opts, mode: m, workers: workers);
        if (need > free)
        {
            if (m.Move) throw new Refusal.NoSpaceToMove(need, free, viaTrash: m.Removal == Removal.Trash);
            throw new Refusal.NoSpace(need, free);
        }
        if (replacing) ForgetOtherLibraries(c, root: root);
        Prepare(c, root: root);

        var report = new Report();
        var @lock = new object();

        if (m.Move)
        {
            // The extra copies first: that is the space the merge gives back, and what
            // the rest of the run works in.
            // Only the identical ones here: a look-alike waits until its kept copy is in
            // the library, verified.
            report.Extras = Tidy.Run(c, removal: m.Removal, identicalOnly: true, rewriting: true,
                                     holdEvidence: true, stop: halt, trash: bin, trashFolder: binFolder);
            // Originals whose clean copy was verified earlier — by a copy made before
            // moving was chosen, or by a run that stopped between the two steps.
            var done = new List<(int, string, string, string?, string?)>();
            using (var st = c.TryPrepare("""
                SELECT o.file_id, o.source, o.target, o.written_sha, o.source_sha FROM output o
                WHERE o.root = ? AND o.state = 'verified' AND o.file_id > 0;
                """))
            {
                if (st != null)
                {
                    st.Bind(1, root);
                    while (st.Step()) done.Add((st.Int(0), st.Text(1) ?? "", st.Text(2) ?? "", st.Text(3), st.Text(4)));
                }
            }
            foreach (var (id, source, target, written, sourceSha) in done)
            {
                if (halt.IsSet) break;
                if (!File.Exists(source)) continue;
                if (Tidy.IsInsidePhotosLibrary(source)) { report.LeftInPhotos += 1; continue; }
                var dest = OnDisk(root, target);
                if (!(written != null && Extractor.ShaOfFile(dest) == written
                      && sourceSha != null && Extractor.ShaOfFile(source) == sourceSha)) { report.NotReleased += 1; continue; }
                var size = SizeOf(source);
                try
                {
                    Release(c, root: root, dest: dest, fileID: id, source: source, sha: sourceSha, removal: m.Removal, trash: bin);
                    report.Released += 1; report.ReleasedBytes += size;
                }
                catch { report.NotReleased += 1; }
            }
        }

        var jobs = Jobs(c, $"""
            SELECT o.file_id, o.source, o.target, {JobColumns("o.cluster_id")}
            FROM output o JOIN file f ON f.id = o.file_id
            LEFT JOIN resolution r ON r.cluster_id = o.cluster_id
            WHERE o.state = 'planned' AND o.root = ? ORDER BY o.target;
            """, st => st.Bind(1, root));
        report.Planned = jobs.Count;
        report.AlreadyDone = c.ScalarInt("SELECT COUNT(*) FROM output WHERE state='verified';");
        var n = Math.Max(1, Math.Min(workers, Math.Max(1, jobs.Count)));

        if (jobs.Count > 0)
        {
            Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = n }, slot =>
            {
                ExifTool? et = null;
                try { et = new ExifTool(); } catch { }
                try
                {
                    var i = slot;
                    while (i < jobs.Count)
                    {
                        if (halt.IsSet) break;
                        var j = jobs[i]; i += n;
                        var final = OnDisk(root, j.Target);
                        var partial = PartialPath(final);
                        void Fail(string why)
                        {
                            Remove(partial);
                            Record(c, j.FileID, state: "failed", error: why);
                            int d;
                            lock (@lock)
                            {
                                report.Failed += 1; report.Failures.Add((j.Source, why));
                                d = report.Written + report.Moved + report.Failed;
                            }
                            progress?.Invoke(d, jobs.Count);
                        }
                        // A name nobody has: never overwrite; a target taken since planning takes the next suffix.
                        string FreeName()
                        {
                            var dest = final;
                            var k = 2;
                            while (Exists(dest))
                            {
                                var e = Paths.Ext(final);
                                dest = Paths.DropExt(final) + $"_{k}." + e; k += 1;
                            }
                            return dest;
                        }
                        if (!File.Exists(j.Source)) { Fail(L("the source file is gone")); continue; }
                        try { Directory.CreateDirectory(Paths.Dir(final)); }
                        catch (Exception error) { Fail(L($"could not create its folder: {error.Message}")); continue; }
                        var t = j.Tags(opts);
                        var mayLeave = m.Move && !Tidy.IsInsidePhotosLibrary(j.Source);

                        // Moving a file that needs nothing written into it: rename it into place.
                        // Nothing is copied, so nothing can run out; on another disk the rename
                        // is refused and the file takes the copy path below.
                        if (mayLeave && t.Count == 0)
                        {
                            if (!(Extractor.ShaOfFile(j.Source) is {} own && own == j.Sha))
                            {
                                Fail(L("it has changed since it was read")); continue;
                            }
                            bool renamed = false, crossDisk = false;
                            string? problem = null;
                            for (var attempt = 0; attempt < 50; attempt++)
                            {
                                var dest = FreeName();
                                var rel = Rel(dest, root);
                                Record(c, j.FileID, state: "committing", target: rel, sha: own);
                                var (how, why) = Native.RenameExcl(j.Source, dest);
                                if (how == Native.Renamed.Done)
                                {
                                    Crash.Point("act.moved");
                                    if (j.Instant is {} instant)
                                    {
                                        try { File.SetLastWriteTimeUtc(dest, Clock.Utc(instant)); } catch { }
                                    }
                                    Record(c, j.FileID, state: "verified", target: rel, sha: own);
                                    renamed = true; break;
                                }
                                if (how == Native.Renamed.Exists) continue;        // taken this instant: next name
                                if (how == Native.Renamed.OtherDisk) crossDisk = true; else problem = why;
                                break;
                            }
                            if (renamed)
                            {
                                int d;
                                lock (@lock) { report.Moved += 1; d = report.Written + report.Moved + report.Failed; }
                                progress?.Invoke(d, jobs.Count); continue;
                            }
                            if (!crossDisk) { Fail(L($"could not be moved: {problem ?? "no free name"}")); continue; }
                            Record(c, j.FileID, state: "planned");
                        }

                        try
                        {
                            Remove(partial);                                // a leftover from a crash
                            // exiftool's own working file, if the run before was killed while it
                            // wrote: left in place, exiftool refuses to write this file again
                            Remove(partial + "_exiftool_tmp");
                            File.Copy(j.Source, partial, overwrite: false); // a clone when the file system can
                        }
                        catch (Exception error) { Fail(L($"could not copy: {error.Message}")); continue; }
                        // The copy is this app's own file: a read-only original must not make
                        // a copy that exiftool cannot write and Undo cannot remove.
                        try
                        {
                            var a = File.GetAttributes(partial);
                            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(partial, a & ~FileAttributes.ReadOnly);
                        }
                        catch { }

                        if (t.Count > 0)
                        {
                            if (et == null) { Fail(L("exiftool did not start")); continue; }
                            try { et.Write(partial, t, extra: j.IsVideo ? new[] { "-api", "QuickTimeUTC=1" } : Array.Empty<string>()); }
                            catch (Exception error) { Fail(L($"writing metadata failed: {error.Message}")); continue; }
                        }

                        // verify against the same definition of identity the grouping used
                        Facts? back;
                        try { back = Extractor.Extract(partial, isImage: !j.IsVideo); } catch { back = null; }
                        if (back == null) { Fail(L("the written file cannot be read back")); continue; }
                        if (t.Count == 0)
                        {
                            if (back.Sha256 != j.Sha) { Fail(L("the copy differs from the original")); continue; }
                        }
                        else if (j.IsVideo)
                        {
                            if (!(j.Duration is {} d0 && back.Duration is {} d1 && Math.Abs(d0 - d1) < 0.05
                                  && Same(back.Frames, j.Frames))) { Fail(L("the written video's frames differ")); continue; }
                        }
                        else
                        {
                            if (back.PixelHash != j.Pixel) { Fail(L("the written image's pixels differ")); continue; }
                            if (t.TryGetValue("EXIF:DateTimeOriginal", out var want) && back.CapturedAt != want)
                            {
                                Fail(L($"the date did not take: read back {back.CapturedAt ?? "nothing"}")); continue;
                            }
                        }
                        if (j.Instant is {} when)
                        {
                            try { File.SetLastWriteTimeUtc(partial, Clock.Utc(when)); } catch { }
                        }
                        var final2 = FreeName();
                        var rel2 = Rel(final2, root);
                        Record(c, j.FileID, state: "committing", target: rel2, sha: back.Sha256);
                        try { File.Move(partial, final2, overwrite: false); }
                        catch (Exception error) { Fail(L($"could not move into place: {error.Message}")); continue; }
                        Crash.Point("act.moved");
                        Record(c, j.FileID, state: "verified", target: rel2, sha: back.Sha256);

                        // The copy is in place and verified; only now may its original go — and
                        // only if it is still the file that was read.
                        long freed = 0;
                        bool stuck = false, inPhotos = false;
                        if (m.Move)
                        {
                            if (!mayLeave) inPhotos = true;
                            else if (Extractor.ShaOfFile(j.Source) == j.Sha)
                            {
                                try
                                {
                                    Release(c, root: root, dest: final2, fileID: j.FileID, source: j.Source, sha: j.Sha, removal: m.Removal, trash: bin);
                                    Crash.Point("act.released");
                                    freed = j.Size;
                                }
                                catch { stuck = true; }
                            }
                            else stuck = true;
                        }
                        int done;
                        lock (@lock)
                        {
                            report.Written += 1;
                            if (freed > 0) { report.Released += 1; report.ReleasedBytes += freed; }
                            if (stuck) report.NotReleased += 1;
                            if (inPhotos) report.LeftInPhotos += 1;
                            done = report.Written + report.Moved + report.Failed;
                        }
                        progress?.Invoke(done, jobs.Count);
                    }
                }
                finally { et?.Dispose(); }
            });
        }
        if (m.Move && !halt.IsSet)
        {
            // identical extras that held a date or place of their own: written into the
            // kept copy now, so they may go — each once that copy is verified in the library
            var held = Tidy.Run(c, removal: m.Removal, identicalOnly: true, rewriting: true,
                                requireKeptInLibrary: true, heldOnly: true,
                                stop: halt, trash: bin, trashFolder: binFolder);
            report.Extras.Moved += held.Moved; report.Extras.Bytes += held.Bytes;
            report.Extras.Skipped += held.Skipped; report.Extras.Reasons.AddRange(held.Reasons);
            if (m.LookAlikes)
            {
                var more = Tidy.Run(c, removal: m.Removal, rewriting: true, lookAlikesOnly: true,
                                    requireKeptInLibrary: true, stop: halt, trash: bin, trashFolder: binFolder);
                report.Extras.Moved += more.Moved; report.Extras.Bytes += more.Bytes;
                report.Extras.Skipped += more.Skipped; report.Extras.Reasons.AddRange(more.Reasons);
                report.Extras.Left = 0; report.Extras.LeftBytes = 0;
            }
            else
            {
                Park(c, root: root, stop: halt, into: report);
            }
        }
        report.HeldBack = Settle(c, root: root);
        report.OnlyCopies = OnlyCopies(c);
        report.Stopped = halt.IsSet;
        return report;
    }

    /// Where look-alikes go when the person has not said to remove them.
    public static string ParkFolder(string root) => root + " look-alikes to check";   // i18n: keep

    /// A move without "also remove look-alikes" still has to empty the folders it is
    /// moving out of: left there, a look-alike loses its kept copy at the next
    /// analysis and would enter the library as a photograph of its own (review 3, 5).
    /// So each is moved — never deleted — to a folder beside the library, named after
    /// the photograph it resembles, for the person to look through. Only once that
    /// photograph is in the library, verified; nothing leaves a Photos library.
    /// (`into` is Swift's `inout Report`: the report is changed in place.)
    public static void Park(Catalog c, string root, Ingest.Stop stop, Report into)
    {
        var report = into;
        var folder = ParkFolder(root);
        foreach (var cand in Tidy.PlanValue(c, rewriting: true).Candidates.Where(x => !x.Identical))
        {
            if (stop.IsSet) break;
            if (!(Tidy.KeptInLibrary(c, cand.KeptID) is {} kept
                  && File.Exists(cand.Path) && Extractor.ShaOfFile(cand.Path) == cand.Sha)) continue;
            report.ParkFolder = folder;
            var stem = Paths.DropExt(Paths.FileName(kept));
            var name = stem + " ~ " + Paths.FileName(cand.Path);
            try { Directory.CreateDirectory(folder); } catch { continue; }
            var dest = Paths.Join(folder, name);
            var k = 2;
            var done = false;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                while (Exists(dest))
                {
                    dest = Paths.Join(folder, Paths.DropExt(name) + $" {k}." + Paths.Ext(name)); k += 1;
                }
                // recorded first: a crash after this leaves a row Undo can settle either way
                NoteParked(c, dest, original: cand.Path, root: root, sha: cand.Sha, partner: cand.KeptID);
                var (how, _) = Native.RenameExcl(cand.Path, dest);
                if (how == Native.Renamed.Done) { done = true; break; }
                if (how == Native.Renamed.Exists) continue;
                if (how == Native.Renamed.OtherDisk)
                {
                    // another disk: copy, check the copy, and only then remove the original
                    var part = PartialPath(dest);
                    Remove(part);
                    var copied = false;
                    try { File.Copy(cand.Path, part, overwrite: false); copied = true; } catch { }
                    if (copied && Extractor.ShaOfFile(part) == cand.Sha
                        && Native.RenameExcl(part, dest).How == Native.Renamed.Done)
                    {
                        Remove(cand.Path); done = true;
                    }
                    else Remove(part);
                }
                break;
            }
            if (done) { report.Parked += 1; report.ParkedBytes += cand.Bytes; }
        }
        report.Extras.Left = Math.Max(0, report.Extras.Left - report.Parked);
        report.Extras.LeftBytes = Math.Max(0, report.Extras.LeftBytes - report.ParkedBytes);
    }

    /// `partner`: the file id of the photograph it resembles, whose original — path and
    /// content — is recorded with it.
    public static void NoteParked(Catalog c, string path, string original, string root, string? sha, int partner)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("""
                INSERT OR REPLACE INTO parked(path, original, root, sha, partner, partner_sha, at)
                SELECT ?, ?, ?, ?, f.path, f.sha256, ? FROM file f WHERE f.id = ?;
                """);
            st.Bind(1, path).Bind(2, original).Bind(3, CanonicalRoot(root)).Bind(4, sha)
              .Bind(5, Clock.Now()).Bind(6, partner).Done();
        });
    }

    /// Put parked look-alikes back where they came from — each only while it is still
    /// the same file, nothing has taken its old place, and the photograph it resembles
    /// is back in its folder too. Without that partner a look-alike back in the folders
    /// would be read as a photograph of its own and copied in at the next save (review
    /// 3, 5). Whatever cannot go back stays parked, and its record with it.
    public static (int Back, int Left) Unpark(Catalog c, string root, Ingest.Stop stop)
    {
        var givenRoot = root;
        root = CanonicalRoot(givenRoot);
        var rows = new List<(string, string, string?, string?, string?)>();
        using (var st = c.TryPrepare("SELECT path, original, sha, partner, partner_sha FROM parked WHERE root = ?;"))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) rows.Add((st.Text(0) ?? "", st.Text(1) ?? "", st.Text(2), st.Text(3), st.Text(4)));
            }
        }
        int back = 0, left = 0;
        void Drop(string p)
        {
            c.TryTransaction(() =>
            {
                using var st = c.Prepare("DELETE FROM parked WHERE path = ?;");
                st.Bind(1, p).Done();
            });
        }
        foreach (var (path, original, sha, partner, partnerSha) in rows)
        {
            if (stop.IsSet) break;
            if (!Exists(path))
            {
                // never moved (a crash before the rename), or the person dealt with it
                Drop(path); continue;
            }
            if (!(partner != null && OriginalExists(partner, sha: partnerSha)
                  && !Exists(original) && Extractor.ShaOfFile(path) == sha)) { left += 1; continue; }
            try { Directory.CreateDirectory(Paths.Dir(original)); } catch { }
            var (how, _) = Native.RenameExcl(path, original);
            if (how == Native.Renamed.Done) { back += 1; Drop(path); continue; }
            // parked from another disk: copy back, check the copy, and only then remove
            // the parked file (second review, 5)
            if (how == Native.Renamed.OtherDisk)
            {
                var part = PartialPath(original);
                Remove(part);
                var copied = false;
                try { File.Copy(path, part, overwrite: false); copied = true; } catch { }
                if (copied && Extractor.ShaOfFile(part) == sha && Native.RenameExcl(part, original).How == Native.Renamed.Done)
                {
                    Remove(path); back += 1; Drop(path); continue;
                }
                Remove(part);
            }
            left += 1;
        }
        var folder = ParkFolder(root);
        try
        {
            var info = new DirectoryInfo(folder);
            if (info.Exists && !info.EnumerateFileSystemInfos().Any(e => !IsHidden(e))) info.Delete(true);
        }
        catch { }
        return (back, left);
    }

    public static void Record(Catalog c, int fileID, string state, string? error = null,
                              string? target = null, string? sha = null)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("""
                UPDATE output SET state=?, error=?, target=COALESCE(?, target), written_sha=?,
                    verified_at=CASE WHEN ?='verified' THEN ? ELSE NULL END
                WHERE file_id=?;
                """);
            st.Bind(1, state).Bind(2, error).Bind(3, target).Bind(4, sha)
              .Bind(5, state).Bind(6, Clock.Now()).Bind(7, fileID).Done();
        });
    }

    /// Change a row's state and name, leaving what was recorded when it was written.
    private static void SetState(Catalog c, int fileID, string state, string target)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("UPDATE output SET state = ?, target = ? WHERE file_id = ?;");
            st.Bind(1, state).Bind(2, target).Bind(3, fileID).Done();
        });
    }

    // MARK: undo

    public sealed record UndoReport
    {
        public int Removed { get; set; }
        public int KeptChanged { get; set; }
        public int Missing { get; set; }
        public int OnlyCopies { get; set; }
        public int MovedBack { get; set; }
        public int Unparked { get; set; }
        public int StillParked { get; set; }
    }

    /// Remove what was written — only files that are still exactly what was written,
    /// and only while the original each was made from is still on disk. A file changed
    /// since (edited, re-tagged) is left alone and reported. One whose original is gone
    /// is the photograph now: if it was moved here unchanged it is moved back to where
    /// it came from; otherwise it stays, and is reported.
    public static UndoReport Undo(Catalog c, string root, Ingest.Stop? stop = null, Action<int, int>? progress = null)
    {
        var givenRoot = root;
        root = CanonicalRoot(givenRoot);
        var halt = stop ?? new Ingest.Stop();
        var r = new UndoReport();
        var rows = new List<(int, string, string?, string, string?)>();
        // `committing`: moved into place by a run that crashed before recording it
        using (var st = c.TryPrepare("SELECT file_id, target, written_sha, source, source_sha FROM output WHERE root = ? AND state IN ('verified','committing','retiring');"))
        {
            if (st != null)
            {
                st.Bind(1, root);
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? "", st.Text(2), st.Text(3) ?? "", st.Text(4)));
            }
        }
        var dirs = new HashSet<string>();
        for (var n = 0; n < rows.Count; n++)
        {
            if (halt.IsSet) return r;                 // what is left stays recorded; Undo again continues
            var (id, target, sha, source, sourceSha) = rows[n];
            progress?.Invoke(n, rows.Count);
            var path = OnDisk(root, target);
            if (!Exists(path)) { r.Missing += 1; Forget(c, id); continue; }
            // A row whose original left the catalog (a negative id) is still tried: a
            // file moved here unchanged goes back where it came from. Before, a move that
            // was stopped and continued left every photo of its first run in the library
            // (second review, 1). Removal itself still needs the original on disk.
            if (Extractor.ShaOfFile(path) != sha) { r.KeptChanged += 1; continue; }
            if (OriginalExists(source, sha: sourceSha))
            {
                Remove(path);
                r.Removed += 1;
            }
            else if (sha != null && sha == sourceSha && !Exists(source))
            {
                // the same bytes as the original, which is not where it was: put it back
                try
                {
                    Directory.CreateDirectory(Paths.Dir(source));
                    File.Move(path, source, overwrite: false);
                    r.MovedBack += 1;
                }
                catch { r.OnlyCopies += 1; continue; }
            }
            else { r.OnlyCopies += 1; continue; }
            dirs.Add(Paths.Dir(path));
            Forget(c, id);
        }
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM output WHERE root = ? AND state NOT IN ('verified','committing','retiring');");
            st.Bind(1, root).Done();
        });
        foreach (var p in Walk(root, rel => rel.Contains(PartialMarker, StringComparison.Ordinal)))
        {
            if (Directory.Exists(p)) { try { Directory.Delete(p, true); } catch { } }
            else Remove(p);
            dirs.Add(Paths.Dir(p));
        }
        // tidy the folders that are now empty, deepest first; never the root itself
        foreach (var d in dirs.OrderByDescending(x => x.Length))
        {
            var cur = d;
            while (cur.Length > root.Length && IsEmptyFolder(cur))
            {
                try { Directory.Delete(cur, false); } catch { }
                cur = Paths.Dir(cur);
            }
        }
        // look-alikes set aside by the move go back where they were (found on real
        // photographs: Undo left 113 of them in the parked folder)
        (r.Unparked, r.StillParked) = Unpark(c, root: root, stop: halt);
        return r;
    }

    private static bool IsEmptyFolder(string dir)
    {
        try { return !Directory.EnumerateFileSystemEntries(dir).Any(); } catch { return false; }
    }

    /// Files in the clean library whose originals are no longer in the catalog.
    public static int OnlyCopies(Catalog c) =>
        c.ScalarInt("SELECT COUNT(*) FROM output WHERE file_id < 0 AND state = 'verified';");

    private static void Forget(Catalog c, int id)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM output WHERE file_id = ?;");
            st.Bind(1, id).Done();
        });
    }

    // MARK: summary, before anything is written

    public sealed record Summary
    {
        public int Photographs { get; set; }
        public int Files { get; set; }
        public int Clips { get; set; }
        public int Undated { get; set; }
        public int InUTC { get; set; }
        public int DatesFilled { get; set; }        // a date written into a file that had none inside it
        public int PlacesRead { get; set; }         // a place written from a sidecar: read, not inferred
        public int PlacesWorkedOut { get; set; }    // a place written that was inferred
        public int ZonesWorkedOut { get; set; }     // an offset written that was inferred
        public long Bytes { get; set; }
        public List<string> Sample { get; set; } = new();
        /// One real rename, to show what happens to names: `IMG_0001.JPG` and the
        /// path it gets. Empty when no photo has a date to be named by.
        public string ExampleFrom { get; set; } = "";
        public string ExampleTo { get; set; } = "";

        public bool Equals(Summary? o) =>
            o != null && Photographs == o.Photographs && Files == o.Files && Clips == o.Clips && Undated == o.Undated
            && InUTC == o.InUTC && DatesFilled == o.DatesFilled && PlacesRead == o.PlacesRead
            && PlacesWorkedOut == o.PlacesWorkedOut && ZonesWorkedOut == o.ZonesWorkedOut && Bytes == o.Bytes
            && Sample.SequenceEqual(o.Sample) && ExampleFrom == o.ExampleFrom && ExampleTo == o.ExampleTo;

        public override int GetHashCode() => HashCode.Combine(Photographs, Files, Clips, Undated, InUTC, Bytes, Sample.Count, ExampleTo);
    }

    /// Swift's `Act.summary(_:options:)`; named apart from the `Summary` type it returns.
    public static Summary SummaryValue(Catalog c, Options options)
    {
        var items = Plan(c);
        var s = new Summary();
        s.Files = items.Count;
        s.Clips = items.Count(i => i.Role == "companion");
        s.Photographs = s.Files - s.Clips;
        s.Undated = items.Count(i => i.Target.StartsWith("Undated/", StringComparison.Ordinal));
        s.InUTC = items.Count(i => i.Target.Contains("Z.", StringComparison.Ordinal));
        s.Sample = items.Take(8).Select(i => i.Target).ToList();
        if (items.FirstOrDefault(i => i.Role == "canonical" && !i.Target.StartsWith("Undated/", StringComparison.Ordinal)) is {} e)
        {
            s.ExampleFrom = Paths.FileName(e.Source); s.ExampleTo = e.Target;
        }
        s.Bytes = c.ScalarLong("""
            SELECT COALESCE(SUM(f.size),0) FROM member m JOIN file f ON f.id = m.file_id
            WHERE m.role IN ('canonical','companion');
            """);
        var canon = "FROM member m JOIN file f ON f.id = m.file_id JOIN resolution r ON r.cluster_id = m.cluster_id WHERE m.role = 'canonical'";
        s.DatesFilled = c.ScalarInt($"SELECT COUNT(*) {canon} AND f.captured_at IS NULL AND r.local_time IS NOT NULL AND r.time_source NOT LIKE 'mtime%' AND r.time_source NOT LIKE '%shown in UTC';");
        s.PlacesRead = c.ScalarInt($"SELECT COUNT(*) {canon} AND f.lat IS NULL AND r.place_source = 'sidecar GPS';");
        if (options.WritePlaces)
        {
            s.PlacesWorkedOut = c.ScalarInt($"SELECT COUNT(*) {canon} AND f.lat IS NULL AND r.lat IS NOT NULL AND r.place_source NOT IN ('measured','sidecar GPS','none');");
        }
        if (options.WriteInferredZones)
        {
            s.ZonesWorkedOut = c.ScalarInt($"SELECT COUNT(*) {canon} AND f.utc_offset IS NULL AND r.utc_offset IS NOT NULL AND r.zone_source NOT IN ('tag','you chose it') AND r.zone_source NOT LIKE 'clock + %';");
        }
        return s;
    }

    // MARK: the file system calls Foundation makes on the Mac

    /// `stat`, `realpath` and `renamex_np(RENAME_EXCL)`, which .NET does not offer:
    /// its `File.Move` copies across disks by itself, and a move here must be refused
    /// there instead, so the copy can be verified before the original goes.
    private static class Native
    {
        public enum Renamed { Done, Exists, OtherDisk, Failed }

        // MARK: stat — the device and file number

        public static (string Dev, string Ino)? Stat(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            try
            {
                if (OperatingSystem.IsWindows()) return WinStat(p);
                var buf = new byte[512];
                int rc;
                if (OperatingSystem.IsMacOS())
                {
                    rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? mac_stat_inode64(p, buf) : mac_stat(p, buf);
                    if (rc != 0) return null;
                    // struct stat (64-bit inode): dev_t st_dev (int32) at 0, ino_t st_ino (uint64) at 8
                    return (BitConverter.ToInt32(buf, 0).ToString(), BitConverter.ToUInt64(buf, 8).ToString());
                }
                rc = linux_stat(p, buf);
                if (rc != 0) return null;
                // Linux x86-64 and arm64: dev_t st_dev (uint64) at 0, ino_t st_ino (uint64) at 8
                return (BitConverter.ToUInt64(buf, 0).ToString(), BitConverter.ToUInt64(buf, 8).ToString());
            }
            catch { return null; }
        }

        [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
        private static extern int mac_stat(string path, byte[] buf);
        [DllImport("libc", EntryPoint = "stat$INODE64", SetLastError = true)]
        private static extern int mac_stat_inode64(string path, byte[] buf);
        [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
        private static extern int linux_stat(string path, byte[] buf);

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh, FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh, FileIndexLow;
        }

        private const uint FILE_READ_ATTRIBUTES = 0x80, FILE_SHARE_ALL = 0x7, OPEN_EXISTING = 3,
                           FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
                                                         uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char[] buf, uint size, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool MoveFileExW(string from, string to, uint flags);

        /// A handle that follows links, as `stat` does, for a file or a folder alike.
        private static SafeFileHandle? Open(string p)
        {
            // CreateFileW stops at 260 characters unless the path says it is long; without
            // this a deep path had no key, and the same-file guards that need two keys
            // were skipped for it
            p = LongPath(p);
            var h = CreateFileW(p, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return h;
        }

        /// `\\?\C:\…` or `\\?\UNC\server\…`: a full path the Windows API takes at any length.
        private static string LongPath(string p)
        {
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)) return p;
            var full = Path.GetFullPath(p);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
        }

        private static (string, string)? WinStat(string p)
        {
            using var h = Open(p);
            if (h == null || !GetFileInformationByHandle(h, out var info)) return null;
            return (info.VolumeSerialNumber.ToString(), (((ulong)info.FileIndexHigh << 32) | info.FileIndexLow).ToString());
        }

        // MARK: realpath — every link followed

        /// The path with every link in it followed; null if it does not exist.
        public static string? RealPath(string p)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var h = Open(p);
                    if (h == null) return null;
                    var buf = new char[32768];
                    var n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
                    if (n == 0 || n >= buf.Length) return null;
                    var s = new string(buf, 0, (int)n);
                    if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s[8..];
                    if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) return s[4..];
                    return s;
                }
                var r = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
                    ? mac_realpath_ext(p, IntPtr.Zero) : realpath(p, IntPtr.Zero);
                if (r == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringUTF8(r); } finally { free(r); }
            }
            catch { return null; }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr realpath(string path, IntPtr resolved);
        [DllImport("libc", EntryPoint = "realpath$DARWIN_EXTSN", SetLastError = true)]
        private static extern IntPtr mac_realpath_ext(string path, IntPtr resolved);
        [DllImport("libc")]
        private static extern void free(IntPtr p);

        // MARK: rename, never over anything and never across disks

        private const int EEXIST = 17, EXDEV = 18, EPERM = 1;
        private static int ENOTSUP => OperatingSystem.IsMacOS() ? 45 : 95;
        private const uint RENAME_EXCL = 0x4;
        private const int ERROR_FILE_EXISTS = 80, ERROR_ALREADY_EXISTS = 183, ERROR_NOT_SAME_DEVICE = 17, ERROR_NOT_SUPPORTED = 50;

        [DllImport("libc", SetLastError = true)]
        private static extern int renamex_np(string from, string to, uint flags);
        [DllImport("libc", SetLastError = true)]
        private static extern int link(string from, string to);
        [DllImport("libc", SetLastError = true)]
        private static extern int unlink(string path);
        [DllImport("libc", SetLastError = true)]
        private static extern int rename(string from, string to);

        /// `renamex_np(from, to, RENAME_EXCL)`: `Exists` when the name is taken,
        /// `OtherDisk` when a rename cannot reach it and only a copy would, and the
        /// system's words for anything else.
        public static (Renamed How, string Problem) RenameExcl(string from, string to)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    // no MOVEFILE_COPY_ALLOWED and no MOVEFILE_REPLACE_EXISTING
                    if (MoveFileExW(from, to, 0)) return (Renamed.Done, "");
                    var err = Marshal.GetLastPInvokeError();
                    if (err == ERROR_FILE_EXISTS || err == ERROR_ALREADY_EXISTS) return (Renamed.Exists, "");
                    if (err == ERROR_NOT_SAME_DEVICE || err == ERROR_NOT_SUPPORTED) return (Renamed.OtherDisk, "");
                    return (Renamed.Failed, new Win32Exception(err).Message);
                }
                if (OperatingSystem.IsMacOS())
                {
                    if (renamex_np(from, to, RENAME_EXCL) == 0) return (Renamed.Done, "");
                    return Errno(Marshal.GetLastPInvokeError());
                }
                // Linux has no renamex_np: a hard link is exclusive and never crosses a disk
                if (link(from, to) == 0)
                {
                    if (unlink(from) == 0) return (Renamed.Done, "");
                    // both names now lead to the file: take the new one away again, so
                    // nothing reports a move that did not happen
                    var ue = Marshal.GetLastPInvokeError();
                    unlink(to);
                    return (Renamed.Failed, $"could not remove the old name (errno {ue})");
                }
                var e = Marshal.GetLastPInvokeError();
                if (e == EPERM || e == ENOTSUP)
                {
                    // a file system without hard links (FAT, exFAT)
                    if (File.Exists(to) || Directory.Exists(to)) return (Renamed.Exists, "");
                    if (rename(from, to) == 0) return (Renamed.Done, "");
                    e = Marshal.GetLastPInvokeError();
                }
                return Errno(e);
            }
            catch (Exception error) { return (Renamed.Failed, error.Message); }
        }

        private static (Renamed, string) Errno(int e) =>
            e == EEXIST ? (Renamed.Exists, "")
            : e == EXDEV || e == ENOTSUP ? (Renamed.OtherDisk, "")
            : (Renamed.Failed, Marshal.GetPInvokeErrorMessage(e));
    }
}
