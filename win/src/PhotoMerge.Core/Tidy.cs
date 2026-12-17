using ImageMagick;

namespace PhotoMerge;

/// Tidy in place: move the extra copies to the Recycle Bin, where they can be put back.
///
/// Three rules, each a way this could otherwise destroy a photograph:
///  1. Nothing inside a Photos library package (`*.photoslibrary`) is touched.
///     Moving a file out of `originals/` corrupts the library that owns it.
///  2. A duplicate is trashed only if its *kept* copy still exists and still has
///     the content the grouping saw — the last copy of a photograph is never moved.
///  3. A duplicate is trashed only if it is itself unchanged since it was read.
/// Every move is recorded, so it can be restored, file by file or all at once.
public static class Tidy
{
    public sealed record Candidate
    {
        public int FileID { get; init; }
        public string Path { get; init; } = "";
        public string? Sha { get; init; }
        public string KeptPath { get; init; } = "";
        public string? KeptSha { get; init; }
        public long Bytes { get; init; }
        /// The same bytes as the kept copy: nothing is lost with it. False for a
        /// look-alike — resized, re-compressed, retouched — which a person confirms.
        public bool Identical { get; set; } = true;
        public int KeptID { get; set; } = 0;
        /// Same size, and the same 64×64 grey fingerprint in a one-picture format. Not
        /// proof: a retouch or a colour change can share it (second review, 1), so such
        /// a copy counts as identical only once `SamePixels` has compared every pixel.
        public bool MaybeSamePixels { get; set; } = false;
        /// It holds a date or a place outside its pixels — in its filename or a sidecar —
        /// that its kept copy does not. In a move that is written into the kept copy, so
        /// the extra may go, but only once that copy is in the library, verified (second
        /// review, 2: removed first, a stopped run left the date nowhere).
        public bool HoldsEvidence { get; set; } = false;
    }

    public sealed record Plan
    {
        public List<Candidate> Candidates { get; set; } = new();
        public int InPhotosLibrary { get; set; }         // refused: rule 1
        /// Refused: the extra carries a date, a place or a camera name that its kept
        /// copy does not. Tidying moves files and rewrites none, so that would leave
        /// the only record of it in the Recycle Bin (audit D5).
        public int Richer { get; set; } = 0;
        public long Bytes => Candidates.Sum(x => x.Bytes);

        public bool Equals(Plan? o) =>
            o != null && InPhotosLibrary == o.InPhotosLibrary && Richer == o.Richer && Candidates.SequenceEqual(o.Candidates);
        public override int GetHashCode() => HashCode.Combine(InPhotosLibrary, Richer, Candidates.Count);
    }

    public static bool IsInsidePhotosLibrary(string path)
    {
        var p = path.ToLowerInvariant();
        return p.Contains(".photoslibrary/", StringComparison.Ordinal) || p.Contains(".photoslibrary\\", StringComparison.Ordinal);
    }

    /// Swift's `Tidy.plan(_:rewriting:)`; named apart from the `Plan` type it returns.
    ///
    /// `rewriting`: the kept copy is about to be written with the group's date and
    /// place (a move into a clean library), so an extra that holds them is not the
    /// only record — it is offered, as a look-alike a person confirms, not refused.
    public static Plan PlanValue(Catalog c, bool rewriting = false)
    {
        var p = new Plan();
        using var st = c.TryPrepare("""
            SELECT d.file_id, fd.path, fd.sha256, fk.path, fk.sha256, fd.size,
                   (fd.captured_at IS NOT NULL AND fk.captured_at IS NULL)
                   OR (fd.lat IS NOT NULL AND fk.lat IS NULL)
                   OR (fd.make IS NOT NULL AND fk.make IS NULL AND fk.model IS NULL),
                   (fd.sha256 IS NOT NULL AND fd.sha256 IS fk.sha256),
                   k.file_id,
                   (fd.pixel_hash IS NOT NULL AND fd.pixel_hash IS fk.pixel_hash
                       AND fd.width = fk.width AND fd.height = fk.height
                       AND fd.mime IN ('image/jpeg','image/png','image/heic') AND fk.mime IN ('image/jpeg','image/png','image/heic')),
                   (fd.name_local IS NOT NULL AND fk.name_local IS NULL)
                   OR (fd.name_utc IS NOT NULL AND fk.name_utc IS NULL)
                   OR (fd.sidecar IS NOT NULL AND fk.sidecar IS NULL)
            FROM member d JOIN file fd ON fd.id = d.file_id
            JOIN member k ON k.cluster_id = d.cluster_id AND k.role IN ('canonical','companion')
                         AND (k.role = 'canonical') = (fd.kind IS NOT 'video' OR NOT EXISTS
                             (SELECT 1 FROM member x WHERE x.cluster_id = d.cluster_id AND x.role = 'companion'))
            JOIN file fk ON fk.id = k.file_id
            WHERE d.role = 'duplicate'
              AND d.file_id NOT IN (SELECT t.file_id FROM trashed t WHERE t.original = fd.path)
            ORDER BY fd.path;
            """);
        if (st != null)
        {
            while (st.Step())
            {
                var path = st.Text(1) ?? "";
                if (IsInsidePhotosLibrary(path)) { p.InPhotosLibrary += 1; continue; }
                bool richer = st.Int(6) != 0, evidence = st.Int(10) != 0;
                // tidying rewrites nothing: such an extra would be the only record (D5)
                if ((richer || evidence) && !rewriting) { p.Richer += 1; continue; }
                p.Candidates.Add(new Candidate { FileID = st.Int(0), Path = path, Sha = st.Text(2),
                                                 KeptPath = st.Text(3) ?? "", KeptSha = st.Text(4), Bytes = st.Long(5),
                                                 Identical = st.Int(7) != 0 && !richer, KeptID = st.Int(8),
                                                 MaybeSamePixels = st.Int(9) != 0 && !richer, HoldsEvidence = evidence });
            }
        }
        return p;
    }

    public sealed record Report
    {
        public int Moved { get; set; }
        public int Skipped { get; set; }
        public long Bytes { get; set; }
        /// The files this run moved, so one Undo puts back just these.
        public List<int> MovedIDs { get; set; } = new();
        /// Look-alikes left where they are, for want of a person's word.
        public int Left { get; set; }
        public long LeftBytes { get; set; }
        public List<string> Reasons { get; set; } = new();

        public bool Equals(Report? o) =>
            o != null && Moved == o.Moved && Skipped == o.Skipped && Bytes == o.Bytes && MovedIDs.SequenceEqual(o.MovedIDs)
            && Left == o.Left && LeftBytes == o.LeftBytes && Reasons.SequenceEqual(o.Reasons);
        public override int GetHashCode() => HashCode.Combine(Moved, Skipped, Bytes, MovedIDs.Count, Left, LeftBytes, Reasons.Count);
    }

    /// The Recycle Bin a file on that volume goes to.
    public static string? SystemTrash(string u) => Platform.TrashFolder(u);

    /// Move a file to the system Recycle Bin; where it went.
    public static string SystemTrashItem(string u) => Platform.Trash(u);

    /// Record a file sent to the Recycle Bin, with where it went left blank until known: a
    /// crash in between must not leave a file in the Recycle Bin that Restore forgot.
    /// Catalogs made by 1.0.0 could give a deleted file's id to a new file; a record
    /// already held under this id for another file is moved aside, not replaced
    /// (audit R7).
    public static void Note(Catalog c, int fileID, string? sha, string original, string trashPath)
    {
        c.TryTransaction(() =>
        {
            using (var aside = c.Prepare("UPDATE trashed SET file_id = (SELECT MIN(MIN(file_id), 0) - 1 FROM trashed) WHERE file_id = ? AND original != ?;"))
                aside.Bind(1, fileID).Bind(2, original).Done();
            using var st = c.Prepare("INSERT OR REPLACE INTO trashed(file_id, sha, original, trash_path, at) VALUES(?,?,?,?,?);");
            st.Bind(1, fileID).Bind(2, sha).Bind(3, original).Bind(4, trashPath)
              .Bind(5, Clock.Now()).Done();
        });
    }

    /// `trash` moves a file and returns where it went — the system Recycle Bin by
    /// default; tests pass a folder of their own (and `trashFolder` naming it) so
    /// they never touch the real one. "" means it went, but where is not known yet:
    /// `Reconcile` finds it by size and hash.
    ///
    /// `removal: Delete` removes for good and records nothing: there is nothing to
    /// put back. `identicalOnly` leaves look-alikes where they are and counts them.
    public static Report Run(Catalog c,
                             Act.Removal removal = Act.Removal.Trash, bool identicalOnly = false, bool rewriting = false,
                             bool lookAlikesOnly = false, bool requireKeptInLibrary = false,
                             bool holdEvidence = false, bool heldOnly = false,
                             HashSet<int>? only = null,
                             Ingest.Stop? stop = null,
                             Func<string, string>? trash = null,
                             Func<string, string?>? trashFolder = null,
                             Action<int, int>? progress = null)
    {
        stop ??= new Ingest.Stop();
        trash ??= SystemTrashItem;
        trashFolder ??= SystemTrash;
        Reconcile(c, trashFolder: trashFolder);
        var r = new Report();
        // `only`: one group's extras, from its own button
        var candidates = PlanValue(c, rewriting: rewriting).Candidates.Where(x => only?.Contains(x.FileID) ?? true).ToList();
        var keptHash = new Dictionary<string, string?>();      // a kept copy is checked once, not once per duplicate
        bool KeptInLibraryOf(int id) => KeptInLibrary(c, id) != null;
        for (var n = 0; n < candidates.Count; n++)
        {
            if (stop.IsSet) break;
            var cand = candidates[n];
            progress?.Invoke(n, candidates.Count);
            void Skip(string why) { r.Skipped += 1; r.Reasons.Add($"{Paths.FileName(cand.Path)}: {why}"); }
            // a later pass of the same run: what an earlier one removed is not news
            if ((lookAlikesOnly || heldOnly) && !File.Exists(cand.Path)) continue;
            if (heldOnly && !cand.HoldsEvidence) continue;
            if (holdEvidence && cand.HoldsEvidence && (cand.Identical || cand.MaybeSamePixels)) continue;   // after the writes
            if (identicalOnly && !cand.Identical)
            {
                // the same fingerprint is a hint, not proof: every pixel is compared now
                var keptAt = File.Exists(cand.KeptPath) ? cand.KeptPath : KeptInLibrary(c, cand.KeptID);
                if (!(cand.MaybeSamePixels && keptAt != null && SamePixels(cand.Path, keptAt)))
                {
                    if (!heldOnly) { r.Left += 1; r.LeftBytes += cand.Bytes; }
                    continue;
                }
            }
            if (lookAlikesOnly && cand.Identical) continue;
            // A look-alike may hold the only date or place; those are written into the
            // kept copy, so it goes only once that copy is written and verified — removed
            // first, a failed write left the date nowhere (review 3, 4).
            if (requireKeptInLibrary && !KeptInLibraryOf(cand.KeptID)) { Skip(L("its kept copy is not in the clean library yet")); continue; }
            // Two names for one file — a hard link, a folder catalogued twice under
            // different spellings — are not two copies: removing "the extra" would
            // remove the photograph (audit D6).
            if (Act.FileKey(cand.Path) is { } fk && fk == Act.FileKey(cand.KeptPath)) { Skip(L("it is the kept copy under another name")); continue; }
            if (!keptHash.TryGetValue(cand.KeptPath, out var kept))
            {
                kept = Extractor.ShaOfFile(cand.KeptPath);
                keptHash[cand.KeptPath] = kept;
            }
            if (kept == null && !File.Exists(cand.KeptPath) && KeptInLibraryOf(cand.KeptID))
            {
                // gone from its folder because it is in the clean library, verified
            }
            else
            {
                if (kept == null || kept != cand.KeptSha) { Skip(L("its kept copy is missing or has changed")); continue; }
            }
            if (Extractor.ShaOfFile(cand.Path) is not {} own) { Skip(L("it is already gone")); continue; }
            if (own != cand.Sha) { Skip(L("it has changed since it was read")); continue; }
            if (removal == Act.Removal.Delete)
            {
                try { File.Delete(cand.Path); Crash.Point("tidy.moved"); r.Moved += 1; r.Bytes += cand.Bytes; r.MovedIDs.Add(cand.FileID); }
                catch (Exception error) { Skip(L($"could not be removed: {error.Message}")); }
                continue;
            }
            Note(c, fileID: cand.FileID, sha: cand.Sha, original: cand.Path, trashPath: "");
            try
            {
                var dest = trash(cand.Path);
                Crash.Point("tidy.moved");
                Note(c, fileID: cand.FileID, sha: cand.Sha, original: cand.Path, trashPath: dest);
                r.Moved += 1; r.Bytes += cand.Bytes; r.MovedIDs.Add(cand.FileID);
            }
            catch (Exception error) { Forget(c, cand.FileID); Skip(L($"could not be moved: {error.Message}")); }
        }
        return r;
    }

    /// Every pixel the same, at the same size and orientation. Decoded in full: the
    /// fingerprint the catalog keeps is a 64×64 grey thumbnail, which a retouch or a
    /// colour change can leave unchanged. (The Mac decodes with ImageIO into an sRGB
    /// RGBA buffer; this port does the same with ImageMagick.)
    public static bool SamePixels(string a, string b)
    {
        static (byte[] Px, long Key, byte[] Icc)? Decode(string p)
        {
            try
            {
                using var all = new MagickImageCollection(p);
                if (all.Count != 1) return null;
                var img = (MagickImage)all[0];
                var orientation = img.Orientation == ImageMagick.Orientation.Undefined ? 1 : (int)img.Orientation;
                long w = img.Width, h = img.Height;
                // The Mac draws both into sRGB through each file's colour profile; setting the
                // colour space here does not apply a profile. So two files with different
                // profiles are never called the same pixels, even if their numbers match:
                // they look different (a missed match only keeps a copy, never loses one)
                var icc = img.GetColorProfile()?.ToByteArray() ?? Array.Empty<byte>();
                img.ColorSpace = ColorSpace.sRGB;
                img.Depth = 8;
                var buf = img.ToByteArray(MagickFormat.Rgba);
                return (buf, orientation * 1_000_000_000L + w * 30_000 + h, icc);
            }
            catch { return null; }
        }
        if (Decode(a) is not { } x || Decode(b) is not { } y || x.Key != y.Key) return false;
        if (!x.Icc.AsSpan().SequenceEqual(y.Icc)) return false;
        return x.Px.AsSpan().SequenceEqual(y.Px);
    }

    /// The kept copy as written into the clean library — its path there — if the file
    /// is still exactly as it was verified. Null otherwise.
    public static string? KeptInLibrary(Catalog c, int id)
    {
        using var st = c.TryPrepare("SELECT root, target, written_sha FROM output WHERE file_id = ? AND state = 'verified';");
        if (st == null) return null;
        st.Bind(1, id);
        if (!st.Step() || st.Text(0) is not { } root || st.Text(1) is not { } target || st.Text(2) is not { } sha) return null;
        // `target` is stored slashed ("2019/07/x.jpg")
        var path = Paths.Join(root, Paths.Sep == '/' ? target : target.Replace('/', Paths.Sep));
        return Extractor.ShaOfFile(path) == sha ? path : null;
    }

    public sealed record RestoreReport
    {
        public int Restored { get; set; }
        public int Missing { get; set; }
        public int Occupied { get; set; }
    }

    /// Put trashed copies back where they were — never over a file that has since
    /// taken the name. `only` restores just those files.
    public static RestoreReport Restore(Catalog c, HashSet<int>? only = null, Ingest.Stop? stop = null,
                                        Func<string, string?>? trashFolder = null)
    {
        stop ??= new Ingest.Stop();
        // From the real Recycle Bin a file is brought back with its record removed too;
        // from a folder a test named, it is simply moved.
        var system = trashFolder == null;
        Reconcile(c, trashFolder: trashFolder ?? SystemTrash);
        var r = new RestoreReport();
        var rows = new List<(int, string, string)>();
        using (var st = c.TryPrepare("SELECT file_id, original, trash_path FROM trashed ORDER BY at DESC;"))
        {
            if (st != null)
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? "", st.Text(2) ?? ""));
        }
        foreach (var (id, original, inTrash) in rows)
        {
            if (!(only?.Contains(id) ?? true)) continue;
            if (stop.IsSet) break;
            if (File.Exists(original) || Directory.Exists(original)) { r.Occupied += 1; continue; }
            if (!File.Exists(inTrash)) { r.Missing += 1; Forget(c, id); continue; }
            try
            {
                if (system) Platform.Untrash(inTrash, original);
                // Platform.Untrash also removes the bin's $I record of a $R file, which
                // would otherwise stay in the Recycle Bin as an entry with nothing behind it;
                // a test folder's files have no such record, and are simply moved
                else Platform.Untrash(inTrash, original);
                Forget(c, id); r.Restored += 1;
            }
            catch { r.Missing += 1; }
        }
        return r;
    }

    /// Settle rows a crash left without a Trash location: if the file never left,
    /// drop the row; if it did, find it in the Trash by its size and hash.
    public static void Reconcile(Catalog c, Func<string, string?> trashFolder)
    {
        var rows = new List<(int, string, string?, long)>();
        using (var st = c.TryPrepare("""
            SELECT t.file_id, t.original, t.sha, COALESCE(f.size, -1) FROM trashed t
            LEFT JOIN file f ON f.id = t.file_id WHERE t.trash_path = '';
            """))
        {
            if (st != null)
                while (st.Step()) rows.Add((st.Int(0), st.Text(1) ?? "", st.Text(2), st.Long(3)));
        }
        foreach (var (id, original, sha, size) in rows)
        {
            if (File.Exists(original) || Directory.Exists(original)) { Forget(c, id); continue; }
            if (trashFolder(original) is not {} folder) continue;
            List<string> names;
            try { names = Directory.EnumerateFileSystemEntries(folder).ToList(); } catch { continue; }
            var found = names.FirstOrDefault(p => SizeOf(p) == size && Extractor.ShaOfFile(p) == sha);
            if (found == null) continue;       // stays pending; Restore reports it missing
            c.TryTransaction(() =>
            {
                using var st = c.Prepare("UPDATE trashed SET trash_path = ? WHERE file_id = ?;");
                st.Bind(1, found).Bind(2, id).Done();
            });
        }
    }

    /// A file's size; -2, which no row has, for anything that is not a readable file.
    private static long SizeOf(string path)
    {
        try { var i = new FileInfo(path); return i.Exists ? i.Length : -2; } catch { return -2; }
    }

    public static void Forget(Catalog c, int id)
    {
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM trashed WHERE file_id = ?;");
            st.Bind(1, id).Done();
        });
    }
}
