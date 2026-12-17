using System.Security;

namespace PhotoMerge;

/// Stages 1 and 2 — find files, then read them — shared by the app and the tests.
///
/// Both are **resumable**: every batch of results is committed as it is produced,
/// so quitting halfway through a library loses at most one batch per worker, and
/// the next run picks up exactly where this one stopped. Before this, extraction
/// held every result in memory and wrote once at the end — an interrupted run of
/// a large library lost all of it.
public static class Ingest
{
    /// Checked from worker threads, where `Task.isCancelled` cannot see the task.
    public sealed class Stop
    {
        private readonly object @lock = new();
        private bool flag = false;
        public void Set() { lock (@lock) { flag = true; } }
        public bool IsSet { get { lock (@lock) { return flag; } } }
    }

    // MARK: exclusions

    /// What a person asked to leave out of a source, one pattern per line. A plain
    /// word is a folder or file name ("Screenshots", "WhatsApp Images"); a pattern
    /// with `*` or `?` is matched against the file name and the relative path
    /// ("*.png", "*/Thumbnails/*"). Case never matters.
    public sealed record Exclusions
    {
        public HashSet<string> Names { get; }
        public List<string> Globs { get; }

        private static readonly char[] newlines = { '\n', '\r', (char)0x0B, (char)0x0C, (char)0x85, (char)0x2028, (char)0x2029 };

        public Exclusions(string? text)
        {
            var lines = (text ?? "").Split(newlines, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => PhotoMerge.Names.TrimSpaces(x).ToLowerInvariant())
                .Where(x => x.Length != 0 && !x.StartsWith('#')).ToList();
            Names = new HashSet<string>(lines.Where(x => !x.Contains('*') && !x.Contains('?') && !x.Contains('/')), StringComparer.Ordinal);
            Globs = lines.Where(x => x.Contains('*') || x.Contains('?') || x.Contains('/')).ToList();
        }

        public bool IsEmpty => Names.Count == 0 && Globs.Count == 0;
        /// True for a directory name that removes the whole subtree.
        public bool ExcludesFolder(string name) => Names.Contains(name.ToLowerInvariant());
        public bool Excludes(string rel)
        {
            var r = rel.ToLowerInvariant();
            var parts = r.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(Names.Contains)) return true;
            var file = parts.Length > 0 ? parts[^1] : r;
            return Globs.Any(g => Glob.Match(g, file) || Glob.Match(g, r));
        }
    }

    // MARK: scan

    /// Files that travel with photographs and are not themselves photographs.
    public static readonly HashSet<string> CompanionExtensions = new(StringComparer.Ordinal)
        { "json", "aae", "xmp", "txt", "ini", "db", "plist", "html", "csv", "md", "log", "url" };

    public sealed record ScanReport
    {
        public int Seen { get; set; } = 0;
        public int Added { get; set; } = 0;
        public int Changed { get; set; } = 0;
        public int Removed { get; set; } = 0;
        public int Excluded { get; set; } = 0;
        /// Sources whose folder is missing — an unplugged drive. Their files are
        /// left exactly as they were: an absent folder is not an empty one.
        public List<string> Unavailable { get; set; } = new();
        /// Sources the system would not let the app read: a folder it was denied access to.
        public List<string> Denied { get; set; } = new();
        /// Folders inside a source that could not be opened; what was known of their
        /// files is kept.
        public List<string> Unreadable { get; set; } = new();
        /// Files that are not a photo or video the app can read — camcorder AVIs,
        /// documents, unknown RAW containers — counted so nobody mistakes "all read"
        /// for "all seen" (review finding 5).
        public int Unrecognised { get; set; } = 0;
    }

    /// True for what the Swift enumerator's `.skipsHiddenFiles` leaves out: dot-files,
    /// and on Windows whatever Explorer hides (Hidden, System).
    private static bool IsHidden(FileSystemInfo e)
    {
        if (e.Name.StartsWith('.')) return true;
        if (!OperatingSystem.IsWindows()) return false;
        try { return (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0; }
        catch { return false; }
    }

    /// A symlink, junction or mount point: something that leads elsewhere. Other
    /// reparse points — a cloud-synced folder's placeholders — are the thing itself.
    private static bool IsLink(FileSystemInfo e)
    {
        try { return (e.Attributes & FileAttributes.ReparsePoint) != 0 && e.LinkTarget != null; }
        catch { return true; }
    }

    public static ScanReport Scan(Catalog c, int? limit = null, Stop? stop = null, Action<int>? progress = null)
    {
        stop ??= new Stop();
        var r = new ScanReport();
        var roots = new List<(int, string, Exclusions)>();
        using (var st = c.TryPrepare("SELECT id, path, exclude FROM source ORDER BY id;"))
        {
            if (st != null)
                while (st.Step()) roots.Add((st.Int(0), st.Text(1) ?? "", new Exclusions(st.Text(2))));
        }

        foreach (var (sid, root, ex) in roots)
        {
            if (!Directory.Exists(root)) { r.Unavailable.Add(root); continue; }
            try
            {
                using var probe = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
                probe.MoveNext();
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or SecurityException)
            {
                r.Denied.Add(root); continue;
            }
            var skipped = new Dictionary<string, int>(StringComparer.Ordinal);      // by extension, for the source's own record
            // what the catalog already knows about this source
            var known = new Dictionary<string, (long Size, double Mtime)>(StringComparer.Ordinal);
            using (var st = c.TryPrepare("SELECT path, size, mtime FROM file WHERE source_id = ?;"))
            {
                if (st != null)
                {
                    st.Bind(1, sid);
                    while (st.Step()) known[st.Text(0) ?? ""] = (st.Long(1), st.Double(2));
                }
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var fresh = new List<(string, string, long, double, Sniff.Result)>();
            var touched = new List<(string, long, double)>();
            var complete = true;
            // A folder the walk could not open — no permission, a share that dropped —
            // is not a folder whose files are gone: nothing under it is forgotten
            // (audit D2; without this its files left the catalog, and their clean copies
            // with them).
            var unread = new List<string>();

            void Flush()
            {
                c.TryTransaction(() =>
                {
                    using (var ins = c.Prepare("""
                        INSERT OR IGNORE INTO file(source_id, path, rel_path, size, mtime, kind, mime, ext)
                        VALUES(?,?,?,?,?,?,?,?);
                        """))
                    {
                        foreach (var f in fresh)
                        {
                            ins.Bind(1, sid).Bind(2, f.Item1).Bind(3, f.Item2).Bind(4, f.Item3).Bind(5, f.Item4)
                               .Bind(6, f.Item5.Kind.RawValue()).Bind(7, f.Item5.Mime)
                               .Bind(8, Paths.Ext(f.Item1).ToLowerInvariant());
                            ins.Done(); ins.Reset();
                        }
                    }
                    // a file that changed since it was read is read again
                    using var up = c.Prepare("UPDATE file SET size=?, mtime=?, state='scanned' WHERE path=?;");
                    foreach (var t in touched) { up.Bind(1, t.Item2).Bind(2, t.Item3).Bind(3, t.Item1).Done(); up.Reset(); }
                });
                fresh.Clear(); touched.Clear();
            }

            // A source reached through a symlink or a junction may report its files
            // under either name, so a relative path is taken against the resolved
            // root first — otherwise every relative path collapses to a bare filename
            // and the folders a file sits in are lost.
            var resolvedRoot = Paths.Real(root);
            string Rel(string path) =>
                Paths.Relative(path, resolvedRoot) ?? Paths.Relative(path, root) ?? Paths.FileName(path);

            // Swift's FileManager enumerator: depth first, a folder before what is in
            // it; hidden entries are neither reported nor entered; links are not followed.
            // Returns false when the walk was cut short.
            bool Walk(string dir)
            {
                List<FileSystemInfo> entries;
                try
                {
                    entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList();
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException or SecurityException)
                {
                    unread.Add(dir);
                    return true;        // a folder that cannot be read is passed over, as the enumerator does
                }
                entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                foreach (var u in entries)
                {
                    if (IsHidden(u)) continue;
                    if (stop.IsSet) { complete = false; return false; }
                    if (limit is { } lim && r.Seen >= lim) { complete = false; return false; }
                    var path = u.FullName;
                    var link = IsLink(u);
                    if (u is not FileInfo fi || link)
                    {
                        if (u is not DirectoryInfo) continue;
                        var descend = !link;
                        // an excluded folder is not walked at all
                        if (!ex.IsEmpty && ex.ExcludesFolder(u.Name)) descend = false;
                        // Another Photos library inside a source is a package, not a folder
                        // of photographs: its derivatives are thumbnails of its originals,
                        // and would show up as duplicates of them (review finding 11).
                        // A source that *is* an originals folder is walked as before.
                        if (Paths.Ext(path) == "photoslibrary" && !Paths.IsInside(resolvedRoot, path)) descend = false;
                        if (descend && !Walk(path)) return false;
                        continue;
                    }
                    long size; double mtime;
                    try { size = fi.Length; mtime = Clock.Epoch(fi.LastWriteTimeUtc); }
                    catch { continue; }     // gone since it was listed
                    if (!ex.IsEmpty)
                    {
                        // an excluded file is simply not seen, so a finished walk forgets it
                        if (ex.Excludes(rel: Rel(path))) { r.Excluded += 1; continue; }
                    }
                    if (known.TryGetValue(path, out var k))
                    {
                        seen.Add(path); r.Seen += 1;
                        if (k.Size != size || Math.Abs(k.Mtime - mtime) > 0.5)
                        {
                            touched.Add((path, size, mtime)); r.Changed += 1;
                        }
                    }
                    else
                    {
                        if (Sniff.SniffValue(path) is not { } kind)              // magic bytes, not extension
                        {
                            var ext = Paths.Ext(path).ToLowerInvariant();
                            // a photo's companions — Takeout .json, Apple .aae, .xmp — are
                            // read as evidence, not photographs; they are not "unrecognised"
                            if (!CompanionExtensions.Contains(ext))
                            {
                                var key = ext.Length == 0 ? "(no extension)" : ext;
                                skipped[key] = skipped.GetValueOrDefault(key) + 1;
                                r.Unrecognised += 1;
                            }
                            continue;
                        }
                        seen.Add(path); r.Seen += 1; r.Added += 1;
                        fresh.Add((path, Rel(path), size, mtime, kind));
                    }
                    if (fresh.Count + touched.Count >= 500) { Flush(); progress?.Invoke(r.Seen); }
                }
                return true;
            }

            Walk(root);
            Flush(); progress?.Invoke(r.Seen);

            // Only a walk that finished may conclude a file is gone, or say what it skipped.
            if (complete)
            {
                var kinds = string.Join(", ", skipped.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal)
                    .Take(8).Select(x => $"{x.Key} ×{x.Value}"));
                c.TryTransaction(() =>
                {
                    using var st = c.Prepare("UPDATE source SET unrecognised = ?, unrecognised_kinds = ? WHERE id = ?;");
                    st.Bind(1, skipped.Values.Sum()).Bind(2, kinds.Length == 0 ? null : kinds).Bind(3, sid).Done();
                });
                r.Unreadable.AddRange(unread);
                var gone = known.Keys.Where(p =>
                    !seen.Contains(p) && !unread.Any(u => p == u || Paths.IsInside(p, u))).ToList();
                if (gone.Count != 0)
                {
                    c.TryTransaction(() =>
                    {
                        using var del = c.Prepare("DELETE FROM file WHERE path = ?;");
                        foreach (var g in gone) { del.Bind(1, g).Done(); del.Reset(); }
                    });
                    r.Removed += gone.Count;
                }
            }
        }
        return r;
    }

    // MARK: extract

    public sealed record ExtractReport
    {
        public int Total { get; set; } = 0;
        public int Done { get; set; } = 0;
        public int Failed { get; set; } = 0;
        public bool Stopped { get; set; } = false;
    }

    /// Read every file not yet read, committing as it goes. A file that cannot be
    /// read is marked `failed` rather than retried forever; it is read again only
    /// if it changes on disk.
    public static ExtractReport Extract(Catalog c, int workers, int batch = 200, Stop? stop = null,
                                        Action<int, int>? progress = null)
    {
        stop ??= new Stop();
        // Once per catalog: clips read by 1.0.2 or earlier that came out with no date are
        // read again, now that the movie header's date is understood (audit R1).
        if (c.Setting("reread_video_dates") == null)
        {
            c.TryTransaction(() =>
            {
                c.Run("UPDATE file SET state='scanned' WHERE kind='video' AND state='extracted' AND utc_instant IS NULL AND captured_at IS NULL;");
            });
            c.SetSetting("reread_video_dates", "1");
        }
        var pending = new List<(int Id, string Path, string Rel, bool IsImage)>();
        using (var st = c.TryPrepare("SELECT id, path, rel_path, kind FROM file WHERE state='scanned' ORDER BY id;"))
        {
            if (st != null)
                while (st.Step()) pending.Add((st.Int(0), st.Text(1) ?? "", st.Text(2) ?? "", st.Text(3) == "image"));
        }
        var index = new Sidecar.Index();
        var r = new ExtractReport { Total = pending.Count };
        if (pending.Count == 0) { CheckIntegrity(c, stop: stop); return r; }
        try
        {
            var @lock = new object();
            var n = Math.Max(1, workers);

            Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = n }, slot =>
            {
                var ok = new List<(int, Facts, Outside)>();
                var bad = new List<int>();
                void Commit()
                {
                    if (ok.Count == 0 && bad.Count == 0) return;
                    Write(c, ok, failed: bad);
                    int d, t;
                    lock (@lock)
                    {
                        r.Done += ok.Count; r.Failed += bad.Count;
                        (d, t) = (r.Done + r.Failed, r.Total);
                    }
                    ok.Clear(); bad.Clear();
                    progress?.Invoke(d, t);
                }
                var i = slot;
                while (i < pending.Count)
                {
                    if (stop.IsSet) break;
                    var p = pending[i];
                    if (Extractor.Extract(p.Path, isImage: p.IsImage) is { } f)
                        ok.Add((p.Id, f, OutsideValue(p.Path, rel: p.Rel, index)));
                    else
                        bad.Add(p.Id);
                    if (ok.Count + bad.Count >= batch) Commit();
                    i += n;
                }
                Commit();
            });
            r.Stopped = stop.IsSet;
            return r;
        }
        finally { CheckIntegrity(c, stop: stop); }
    }

    /// Files read before the catalog recorded whether a file is all there (1.0.2 and
    /// earlier) are checked once, from a few kilobytes each: 1 whole, 0 cut short,
    /// -1 cannot say. A file that cannot be opened now is left for next time.
    public static void CheckIntegrity(Catalog c, Stop? stop = null)
    {
        stop ??= new Stop();
        var rows = new List<(int, string)>();
        using (var st = c.TryPrepare("SELECT id, path FROM file WHERE state='extracted' AND intact IS NULL ORDER BY id;"))
        {
            if (st != null)
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? ""));
        }
        var done = new List<(int, int)>();
        void Flush()
        {
            if (done.Count == 0) return;
            c.TryTransaction(() =>
            {
                using var st = c.Prepare("UPDATE file SET intact = ? WHERE id = ?;");
                foreach (var (id, v) in done) { st.Bind(1, v).Bind(2, id).Done(); st.Reset(); }
            });
            done.Clear();
        }
        foreach (var (id, path) in rows)
        {
            if (stop.IsSet) break;
            if (!IsReadableFile(path)) continue;
            done.Add((id, Integrity.Check(path) is { } ok ? (ok ? 1 : 0) : -1));
            if (done.Count >= 500) Flush();
        }
        Flush();
    }

    /// `FileManager.isReadableFile(atPath:)`: a file that exists and may be opened for reading.
    private static bool IsReadableFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch { return false; }
    }

    /// What a file's surroundings say about it: its Takeout sidecar, its name, and
    /// the folders it sits in. Recorded beside what the file itself says, never
    /// merged into it, so the resolver can rank them and the UI can show which won.
    public sealed record Outside
    {
        public string? Sidecar { get; set; }
        public string? SidecarRule { get; set; }
        public global::PhotoMerge.Sidecar.Facts? Sc { get; set; }
        public Names.Claim? Name { get; set; }
        public string? Album { get; set; }
        public int? FolderYear { get; set; }
    }

    /// Swift's `Ingest.outside(_:rel:_:)` — `Outside` is the nested type's name in C#.
    public static Outside OutsideValue(string path, string rel, Sidecar.Index index)
    {
        var o = new Outside();
        if (Sidecar.Find(path, index) is { } found)
        {
            byte[]? d;
            try { d = File.ReadAllBytes(found.Path); } catch { d = null; }
            if (d != null) { o.Sidecar = found.Path; o.SidecarRule = found.Rule; o.Sc = Sidecar.Parse(d); }
        }
        // the name before export, when Takeout renamed the file
        o.Name = Names.ClaimValue(Paths.FileName(path))
            ?? (o.Sc?.Title is { } title ? Names.ClaimValue(title) : null);
        (o.FolderYear, o.Album) = Names.Folder(rel);
        return o;
    }

    public static void Write(Catalog c, IReadOnlyList<(int, Facts, Outside)> rows, IReadOnlyList<int>? failed = null)
    {
        c.TryTransaction(() =>
        {
            using (var st = c.Prepare("""
                UPDATE file SET sha256=?, pixel_hash=?, dhash64=?, width=?, height=?,
                    captured_at=?, utc_offset=?, lat=?, lon=?, make=?, model=?,
                    thumb=?, duration=?, frames=?, ev=?,
                    utc_instant=?, utc_source=?, sidecar=?, sidecar_rule=?, sc_lat=?, sc_lon=?,
                    name_local=?, name_utc=?, name_rule=?, album=?, folder_year=?, title=?,
                    content_id=?, motion=?, intact=?, state='extracted'
                WHERE id=?;
                """))
            {
                foreach (var (id, f, o) in rows)
                {
                    // the most direct instant: the container's, else the sidecar's
                    (double? u, string? us) = f.UtcInstant != null ? (f.UtcInstant, "video container")
                        : o.Sc?.TakenUTC != null ? (o.Sc?.TakenUTC, "Takeout sidecar") : ((double?)null, (string?)null);
                    string? nl = null; double? nu = null; string? nr = null;
                    switch (o.Name)
                    {
                        case Names.Claim.Wall w: nl = w.T; nr = w.Rule; break;
                        case Names.Claim.Utc w: nu = w.T; nr = w.Rule; break;
                        case null: break;
                    }
                    st.Bind(1, f.Sha256).Bind(2, f.PixelHash).Bind(3, f.Dhash64)
                      .Bind(4, f.Width).Bind(5, f.Height)
                      .Bind(6, f.CapturedAt).Bind(7, f.UtcOffset)
                      .Bind(8, f.Lat).Bind(9, f.Lon)
                      .Bind(10, f.Make).Bind(11, f.Model).Bind(12, f.Thumb)
                      .Bind(13, f.Duration).Bind(14, f.Frames).Bind(15, f.Ev)
                      .Bind(16, u).Bind(17, us).Bind(18, o.Sidecar).Bind(19, o.SidecarRule)
                      .Bind(20, o.Sc?.Lat).Bind(21, o.Sc?.Lon)
                      .Bind(22, nl).Bind(23, nu).Bind(24, nr).Bind(25, o.Album).Bind(26, o.FolderYear)
                      .Bind(27, o.Sc?.Title).Bind(28, f.ContentID).Bind(29, f.Motion)
                      .Bind(30, f.Intact is { } whole ? (whole ? 1 : 0) : -1).Bind(31, id);
                    st.Done(); st.Reset();
                }
            }
            using var fs = c.Prepare("UPDATE file SET state='failed' WHERE id=?;");
            foreach (var id in failed ?? Array.Empty<int>()) { fs.Bind(1, id).Done(); fs.Reset(); }
        });
    }

    /// Performance cores on the Mac (SPIKES §3); here, all but two of the logical cores.
    public static readonly int Workers = Math.Max(2, Environment.ProcessorCount - 2);
}
