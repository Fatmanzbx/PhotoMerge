import Foundation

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
///    then is its original removed — to the Trash, or for good, as the person chose;
///  - nothing is ever taken out of an Apple Photos library.
/// Every step is recorded before it is taken, so a run that stops can be continued.
enum Act {

    /// How an original leaves once its clean copy is verified.
    enum Removal: String, Codable { case trash, delete }

    struct Mode: Equatable, Codable {
        /// Build the clean library out of the originals rather than beside them.
        var move = false
        var removal = Removal.trash
        /// Also remove extras that only look the same — resized, re-compressed, or
        /// carrying a date their kept copy lacks. Off until the person says so:
        /// without it only extras with the same bytes, or every pixel the same, go.
        var lookAlikes = false
        static let copy = Mode()
    }

    // MARK: options

    struct Options: Equatable, Codable {
        /// Write worked-out places into files that have none. Measured places are
        /// already in the file and are never overwritten.
        var writePlaces = true
        /// Write worked-out timezones. A zone read from the file is always written.
        var writeInferredZones = true
    }

    // MARK: plan

    struct Item: Equatable {
        let clusterID: Int
        let fileID: Int
        let role: String            // canonical | companion
        let source: String
        let target: String          // relative to the output root
    }

    /// Choose a target for every kept copy and companion. Deterministic: the same
    /// catalog always plans the same tree.
    static func plan(_ c: Catalog) -> [Item] {
        struct Row { let cid: Int; let fid: Int; let role: String; let path: String; let mime: String?
                     let local: String?; let timeSource: String }
        var rows: [Row] = []
        if let st = try? c.prepare("""
            SELECT m.cluster_id, f.id, m.role, f.path, f.mime, r.local_time, COALESCE(r.time_source,'none')
            FROM member m JOIN file f ON f.id = m.file_id
            LEFT JOIN resolution r ON r.cluster_id = m.cluster_id
            WHERE m.role IN ('canonical','companion')
            ORDER BY r.local_time, m.cluster_id, CASE m.role WHEN 'canonical' THEN 0 ELSE 1 END;
            """) {
            while st.step() {
                rows.append(Row(cid: st.int(0), fid: st.int(1), role: st.text(2) ?? "", path: st.text(3) ?? "",
                                mime: st.text(4), local: st.text(5), timeSource: st.text(6) ?? "none"))
            }
            st.finalize()
        }
        var used = Set<String>()               // lowercased: APFS is usually case-insensitive
        var stemOf: [Int: String] = [:]        // a clip shares its still's stem
        var out: [Item] = []
        for r in rows {
            let ext = outputExtension(r.path, mime: r.mime)
            var stem: String
            if let s = stemOf[r.cid] {
                stem = s
            } else {
                stem = baseStem(r.local, timeSource: r.timeSource, original: r.path)
                var n = 1, candidate = stem
                // a stem is taken if any file already uses it, whatever its extension
                while used.contains(candidate.lowercased()) { n += 1; candidate = "\(stem)_\(n)" }
                stem = candidate
                used.insert(stem.lowercased())
                stemOf[r.cid] = stem
            }
            out.append(Item(clusterID: r.cid, fileID: r.fid, role: r.role, source: r.path, target: stem + "." + ext))
        }
        return out
    }

    static func baseStem(_ local: String?, timeSource: String, original: String) -> String {
        // A file date is when a file was copied, not when it was taken; a name built
        // from it would look like a capture time. Such files keep their own names.
        guard let t = local, let p = Resolver.parse(t), !timeSource.hasPrefix("mtime") else {
            let name = ((original as NSString).lastPathComponent as NSString).deletingPathExtension
            return "Undated/" + name
        }
        // a time shown in UTC for want of a zone says so in its name
        let z = timeSource.hasSuffix("shown in UTC") ? "Z" : ""
        return String(format: "%04d/%02d/%04d%02d%02d_%02d%02d%02d%@", p.y, p.mo, p.y, p.mo, p.d, p.h, p.mi, p.sec, z)
    }

    /// The file's real type decides, not its name: an HEIC called `.jpg` is written
    /// as `.heic`. A matching original extension is kept, lowercased.
    static func outputExtension(_ path: String, mime: String?) -> String {
        let ext = (path as NSString).pathExtension.lowercased()
        let families: [String: [String]] = [
            "image/jpeg": ["jpg", "jpeg"], "image/heic": ["heic", "heif", "avif"], "image/png": ["png"],
            "image/gif": ["gif"], "image/webp": ["webp"],
            "video/mp4": ["mov", "mp4", "m4v", "3gp"],
        ]
        // The TIFF container holds most camera RAW formats (NEF, ARW, CR2, ORF, DNG…),
        // each with a name its converters insist on: a RAW keeps its own extension
        // (review finding 6). Only a missing one is normalised.
        // …unless the name claims another format outright: exiftool refuses to write a
        // TIFF called `.jpg`.
        if mime == "image/tiff" {
            return ext.isEmpty || families.values.contains(where: { $0.contains(ext) }) ? "tif" : ext
        }
        guard let mime, let fam = families[mime] else { return ext.isEmpty ? "bin" : ext }
        return fam.contains(ext) ? ext : fam[0] == "mov" ? "mp4" : fam[0]
    }

    // MARK: tags

    /// The metadata to write for one file: the full capture-date set, so that no
    /// reader finds a stale date that outranks EXIF (ROADMAP v1.1), and a place
    /// where the file has none. `ModifyDate` is left alone — it means last modified.
    static func tags(isVideo: Bool, local: String?, offset: String?, zoneSource: String,
                     timeSource: String, lat: Double?, lon: Double?, placeSource: String,
                     fileHasGPS: Bool, options: Options, mime: String? = nil) -> [String: String] {
        var t: [String: String] = [:]
        // GIF has no EXIF; its dates live in XMP alone (review finding 10). WebP can
        // carry EXIF and keeps it (round 2, R8).
        let xmpOnly = mime == "image/gif"
        // A clock shown in UTC for want of a zone is not a local time: write no date.
        if let local, !timeSource.hasSuffix("shown in UTC"), !timeSource.hasPrefix("mtime") {
            let zoneRead = zoneSource == "tag" || zoneSource.hasPrefix("clock + ")
                || zoneSource == "you chose it" || zoneSource == "you corrected it"
            let off = (offset != nil && (zoneRead || options.writeInferredZones)) ? offset : nil
            let (d, h) = (String(local.prefix(10)), String(local.suffix(8)))
            if isVideo {
                if let off {
                    // QuickTime dates are UTC; with the offset given, exiftool converts.
                    t["QuickTime:CreateDate"] = local + off
                    t["QuickTime:MediaCreateDate"] = local + off
                    t["Keys:CreationDate"] = local + off
                }
            } else if xmpOnly {
                t["XMP-xmp:CreateDate"] = local + (off ?? "")
                t["XMP-photoshop:DateCreated"] = local + (off ?? "")
                t["XMP-exif:DateTimeOriginal"] = local + (off ?? "")
            } else {
                t["EXIF:DateTimeOriginal"] = local
                t["EXIF:CreateDate"] = local
                t["XMP-xmp:CreateDate"] = local + (off ?? "")
                t["XMP-photoshop:DateCreated"] = local + (off ?? "")
                t["IPTC:DateCreated"] = d
                t["IPTC:TimeCreated"] = h + (off ?? "")
                if let off {
                    t["EXIF:OffsetTimeOriginal"] = off
                    t["EXIF:OffsetTimeDigitized"] = off
                }
            }
        }
        // A place the app worked out is never written on a file dated only by its
        // copy date: there is no moment for it to belong to (review finding 2).
        let placeRead = placeSource == "measured" || placeSource == "sidecar GPS"
            || placeSource.hasPrefix("your rule: ") || placeSource == "you entered it" || placeSource == "you confirmed it"
        if let lat, let lon, !fileHasGPS, placeSource != "none", placeRead || !Resolver.unreliableTime(timeSource),
           options.writePlaces || placeSource == "measured" || placeSource == "sidecar GPS"
                || placeSource.hasPrefix("your rule: ") || placeSource == "you entered it" || placeSource == "you confirmed it" {
            if isVideo {
                t["Keys:GPSCoordinates"] = String(format: "%.6f, %.6f, 0", lat, lon)
            } else if xmpOnly {
                t["XMP-exif:GPSLatitude"] = String(format: "%.7f%@", abs(lat), lat >= 0 ? "N" : "S")
                t["XMP-exif:GPSLongitude"] = String(format: "%.7f%@", abs(lon), lon >= 0 ? "E" : "W")
            } else {
                t["EXIF:GPSLatitude"] = String(format: "%.7f", abs(lat))
                t["EXIF:GPSLatitudeRef"] = lat >= 0 ? "N" : "S"
                t["EXIF:GPSLongitude"] = String(format: "%.7f", abs(lon))
                t["EXIF:GPSLongitudeRef"] = lon >= 0 ? "E" : "W"
            }
        }
        return t
    }

    // MARK: run

    enum Refusal: Error, CustomStringConvertible {
        case insideSource(String), containsSource(String), noWriter, noSpace(need: Int, free: Int), notEmpty(String)
        case otherLibrary(String), noSpaceToMove(need: Int, free: Int, viaTrash: Bool)
        var description: String {
            switch self {
            case .otherLibrary(let r):
                return L("This catalog already keeps track of a clean library in \((r as NSString).lastPathComponent). Starting another here stops tracking that one: its files stay, but it can no longer be continued or removed from here.")
            case .noSpaceToMove(let need, let free, let viaTrash):
                return L("Not enough space even to move: this needs about \(byteString(need)) free and there is \(byteString(free)).")
                     + (viaTrash ? L(" Originals sent to the Trash keep their space until it is emptied — empty the Trash, or choose to remove originals once their copy is verified.") : L(" Free some space and try again; nothing has been changed."))
            case .noSpace(let need, let free):
                return L("Not enough space: this needs about \(byteString(need)) and the destination has ")
                     + L("\(byteString(free)) free. Choose a larger drive; nothing has been written.")
            case .insideSource(let s): return L("The destination is inside a source (\(s)). The copy would be read back as more photographs.")
            case .containsSource(let s): return L("A source (\(s)) is inside the destination. Choose an empty folder elsewhere.")
            case .noWriter: return L("exiftool is missing, so dates and places cannot be written losslessly.")
            case .notEmpty(let r): return L("\((r as NSString).lastPathComponent) already has files in it that PhotoMerge did not write. Choose an empty folder, so the library stays one file per photograph.")
            }
        }
    }

    struct Report { var planned = 0, written = 0, alreadyDone = 0, failed = 0, onlyCopies = 0, stopped = false
                    var failures: [(String, String)] = []
                    // move mode
                    /// Renamed into place: nothing copied, nothing to remove.
                    var moved = 0
                    /// Originals removed after their written copy was verified.
                    var released = 0, releasedBytes = 0
                    /// Originals that could not be removed; they are in both places.
                    var notReleased = 0
                    /// Kept files inside an Apple Photos library: copied, never removed.
                    var leftInPhotos = 0
                    var extras = Tidy.Report()
                    /// Earlier copies set aside for a replacement that did not arrive.
                    var heldBack = 0
                    /// Look-alikes moved to the folder beside the library for a person to check.
                    var parked = 0, parkedBytes = 0
                    var parkFolder: String? = nil }

    static let partialMarker = ".photomerge-partial"
    /// A written copy that a keeper change has replaced waits under this name until
    /// its replacement is verified (audit D9).
    static let retiredMarker = ".photomerge-retired"

    static func retiredPath(_ final: String) -> String {
        let ext = (final as NSString).pathExtension
        return (final as NSString).deletingPathExtension + retiredMarker + (ext.isEmpty ? "" : "." + ext)
    }

    /// `20210414_080000.photomerge-partial.mov`: the real extension stays last,
    /// because AVFoundation identifies a container by it — with the marker at the
    /// end it could not open the written video to verify it, and every one failed.
    static func partialPath(_ final: String) -> String {
        let ext = (final as NSString).pathExtension
        return (final as NSString).deletingPathExtension + partialMarker + (ext.isEmpty ? "" : "." + ext)
    }

    /// One spelling of a path, decided by its text alone: no trailing slash, no "."
    /// or "..", nothing that depends on whether the path exists yet.
    /// `standardizedFileURL` strips "/private" only for paths that already exist,
    /// so the first write stored one root and every later write another, and the
    /// manifest matched nothing (review round 2, R2). This is the only function
    /// allowed to spell a root for `output.root`.
    static func canonicalRoot(_ p: String) -> String {
        var parts: [String] = []
        for c in p.split(separator: "/", omittingEmptySubsequences: true) {
            if c == "." { continue }
            if c == ".." { _ = parts.popLast(); continue }
            parts.append(String(c))
        }
        return "/" + parts.joined(separator: "/")
    }

    /// Which file a path names — the same for every spelling of it: another case on a
    /// case-insensitive disk, a symlink, a different normalisation.
    static func fileKey(_ p: String) -> String? {
        var st = stat()
        return stat(p, &st) == 0 ? "\(st.st_dev):\(st.st_ino)" : nil
    }

    /// The path with every link in it followed. A path that does not exist yet is
    /// resolved as far as it does, and the rest appended.
    static func resolved(_ p: String) -> String {
        var cur = p, rest: [String] = []
        while cur != "/" && !cur.isEmpty {
            if let r = realpath(cur, nil) {
                defer { free(r) }
                return canonicalRoot(([String(cString: r)] + rest.reversed()).joined(separator: "/"))
            }
            rest.append((cur as NSString).lastPathComponent)
            cur = (cur as NSString).deletingLastPathComponent
        }
        return canonicalRoot(p)
    }

    /// The path and every folder above it, nearest first.
    static func ancestors(_ p: String) -> [String] {
        var out: [String] = [], cur = p
        while true {
            out.append(cur)
            let up = (cur as NSString).deletingLastPathComponent
            if up == cur || up.isEmpty { break }
            cur = up
        }
        return out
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
    static func check(_ c: Catalog, root: String, replacing: Bool = false) throws {
        let known = c.scalarInt("SELECT COUNT(*) FROM output WHERE root = '\(root.replacingOccurrences(of: "'", with: "''"))';")
        if known == 0, holdsFiles(root) { throw Refusal.notEmpty(root) }
        // Both sides are followed through every link first: a link whose target lies
        // deeper inside a source has no folder of the source among its textual
        // ancestors, and passed (review 3, 2 — the next move then read the library back
        // as originals and removed it).
        let real = resolved(root)
        let above = Set((ancestors(root) + ancestors(real)).compactMap(fileKey))
        let own = fileKey(root)
        if let st = try? c.prepare("SELECT path FROM source;") {
            defer { st.finalize() }
            while st.step() {
                let s = canonicalRoot(st.text(0) ?? ""), rs = resolved(s)
                for (r, src) in [(root, s), (real, rs)] {
                    if (r + "/").hasPrefix(src + "/") { throw Refusal.insideSource(s + "/") }
                    if (src + "/").hasPrefix(r + "/") { throw Refusal.containsSource(s + "/") }
                }
                if let k = fileKey(s), above.contains(k) { throw Refusal.insideSource(s + "/") }
                if let own, (ancestors(s) + ancestors(rs)).contains(where: { fileKey($0) == own }) { throw Refusal.containsSource(s + "/") }
            }
        }
        // asked last: a folder that would be refused anyway is not offered as a new
        // library first (second review, 9)
        if !replacing, let other = otherLibrary(c, root: root) { throw Refusal.otherLibrary(other) }
    }

    /// Does the folder hold any file a person would see? Empty folders do not count:
    /// an Undo that was interrupted leaves the year folders it had emptied, and the
    /// next save into the same place was refused as "not empty".
    static func holdsFiles(_ root: String) -> Bool {
        guard let walk = FileManager.default.enumerator(at: URL(fileURLWithPath: root),
                                                        includingPropertiesForKeys: [.isDirectoryKey],
                                                        options: [.skipsHiddenFiles]) else { return false }
        for case let u as URL in walk {
            if (try? u.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory != true { return true }
        }
        return false
    }

    /// Another destination this catalog has written files to, if any.
    static func otherLibrary(_ c: Catalog, root: String) -> String? {
        guard let st = try? c.prepare("SELECT root FROM output WHERE root != ? AND state IN ('verified','committing','retiring') LIMIT 1;") else { return nil }
        defer { st.finalize() }
        st.bind(1, root)
        return st.step() ? st.text(0) : nil
    }

    /// Stop tracking every library but `root`. No file is touched.
    static func forgetOtherLibraries(_ c: Catalog, root: String) {
        try? c.transaction { let st = try c.prepare("DELETE FROM output WHERE root != ?;")
                             st.bind(1, root).done(); st.finalize() }
    }

    // MARK: jobs

    /// One file to write, with everything needed to decide what goes into it.
    struct Job {
        let fileID: Int; let source: String; let target: String; let isVideo: Bool
        let pixel: String?; let sha: String?; let frames: Data?; let duration: Double?
        let fileHasGPS: Bool; let mime: String?
        let local: String?; let offset: String?; let zoneSource: String; let timeSource: String
        let lat: Double?; let lon: Double?; let placeSource: String; let instant: Double?
        let size: Int
        /// The camera named by another copy in the group, when this file names none.
        var camera: (make: String?, model: String?)? = nil

        /// An image that could not be decoded is copied as-is: with no pixels to
        /// compare against, a written copy could not be verified.
        func tags(_ options: Options) -> [String: String] {
            let decodable = isVideo ? (duration != nil) : (pixel != nil)
            guard decodable else { return [:] }
            var t = Act.tags(isVideo: isVideo, local: local, offset: offset, zoneSource: zoneSource,
                             timeSource: timeSource, lat: lat, lon: lon, placeSource: placeSource,
                             fileHasGPS: fileHasGPS, options: options, mime: mime)
            // Date and place come from every copy of the photograph; so does the camera's
            // name, when the kept copy lost it and a discarded one still has it.
            if !isVideo, mime != "image/gif", let camera {
                if let m = camera.make, !m.isEmpty { t["EXIF:Make"] = m }
                if let m = camera.model, !m.isEmpty { t["EXIF:Model"] = m }
            }
            return t
        }
    }

    /// `cluster` is the SQL expression for the row's cluster id.
    private static func jobColumns(_ cluster: String) -> String { """
        f.kind, f.pixel_hash, f.sha256, f.frames, f.duration, f.lat IS NOT NULL, r.local_time, r.utc_offset,
        COALESCE(r.zone_source,'none'), COALESCE(r.time_source,'none'), r.lat, r.lon,
        COALESCE(r.place_source,'none'), r.instant, f.mime, f.size,
        f.make IS NULL AND f.model IS NULL,
        (SELECT d.make FROM member dm JOIN file d ON d.id = dm.file_id
          WHERE dm.cluster_id = \(cluster) AND dm.role != 'companion' AND (d.make IS NOT NULL OR d.model IS NOT NULL) ORDER BY d.id LIMIT 1),
        (SELECT d.model FROM member dm JOIN file d ON d.id = dm.file_id
          WHERE dm.cluster_id = \(cluster) AND dm.role != 'companion' AND (d.make IS NOT NULL OR d.model IS NOT NULL) ORDER BY d.id LIMIT 1)
        """ }

    /// `sql` selects file id, source path and target, then `jobColumns`.
    private static func jobs(_ c: Catalog, _ sql: String, bind: (Statement) -> Void = { _ in }) -> [Job] {
        var out: [Job] = []
        guard let st = try? c.prepare(sql) else { return out }
        bind(st)
        while st.step() {
            out.append(Job(fileID: st.int(0), source: st.text(1) ?? "", target: st.text(2) ?? "",
                           isVideo: st.text(3) == "video", pixel: st.text(4), sha: st.text(5),
                           frames: st.blob(6), duration: st.isNull(7) ? nil : st.double(7),
                           fileHasGPS: st.int(8) != 0, mime: st.text(17), local: st.text(9), offset: st.text(10),
                           zoneSource: st.text(11) ?? "none", timeSource: st.text(12) ?? "none",
                           lat: st.isNull(13) ? nil : st.double(13), lon: st.isNull(14) ? nil : st.double(14),
                           placeSource: st.text(15) ?? "none", instant: st.isNull(16) ? nil : st.double(16),
                           size: st.int(18),
                           camera: st.int(19) != 0 && (st.text(20) != nil || st.text(21) != nil) ? (st.text(20), st.text(21)) : nil))
        }
        st.finalize()
        return out
    }

    /// Space still needed at the destination, and space free there.
    ///
    /// Copying: every file gets new metadata, so exiftool writes each one in full —
    /// an APFS clone saves nothing once a file is rewritten. A 2% margin plus 1 GB
    /// for the volume itself.
    ///
    /// Moving: a file renamed on its own disk needs nothing. One that must be
    /// rewritten exists twice only until it is verified — so the need is the largest
    /// such file per worker when originals are removed outright, and all of them
    /// when they go to the Trash, which gives no space back until it is emptied.
    /// A file coming from another disk, or one that stays behind in a Photos
    /// library, needs its full size here either way.
    static func space(_ c: Catalog, root: String, options: Options = Options(), mode: Mode = .copy,
                      workers: Int = 1) -> (need: Int, free: Int) {
        let r = root.replacingOccurrences(of: "'", with: "''")
        var probe = URL(fileURLWithPath: root)
        while !FileManager.default.fileExists(atPath: probe.path) && probe.path != "/" { probe.deleteLastPathComponent() }
        // The smaller of "free now" and "free if macOS purges what it can": a long
        // write should not depend on the system reclaiming space in time.
        let v = try? probe.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey,
                                                    .volumeAvailableCapacityKey])
        // On volumes other than the startup disk the "important usage" figure is often
        // zero, which is "not known", not "full" (review 3, 8).
        let important = v?.volumeAvailableCapacityForImportantUsage.map(Int.init) ?? 0
        let now = v?.volumeAvailableCapacity ?? Int.max
        let free = important > 0 ? min(important, now) : now

        guard mode.move else {
            let remaining = c.scalarInt("""
                SELECT COALESCE(SUM(f.size),0) FROM member m JOIN file f ON f.id = m.file_id
                WHERE m.role IN ('canonical','companion')
                  AND f.id NOT IN (SELECT file_id FROM output WHERE state='verified' AND root='\(r)');
                """)
            return (remaining > 0 ? remaining + remaining / 50 + 1_000_000_000 : 0, free)
        }
        func device(_ p: String) -> dev_t? { var st = stat(); return stat(p, &st) == 0 ? st.st_dev : nil }
        let here = device(probe.path)
        let pending = jobs(c, """
            SELECT f.id, f.path, '', \(jobColumns("m.cluster_id"))
            FROM member m JOIN file f ON f.id = m.file_id LEFT JOIN resolution r ON r.cluster_id = m.cluster_id
            WHERE m.role IN ('canonical','companion')
              AND f.id NOT IN (SELECT file_id FROM output WHERE state='verified' AND root='\(r)');
            """)
        var sum = 0, largest = 0
        for j in pending {
            let sameDisk = here != nil && device(j.source) == here
            if !sameDisk || Tidy.isInsidePhotosLibrary(j.source) { sum += j.size; continue }
            if j.tags(options).isEmpty { continue }                    // a rename
            if mode.removal == .trash { sum += j.size }
            largest = max(largest, j.size)
        }
        // While a file is rewritten its copy and exiftool's own temporary file are both on
        // disk beside the original: twice its size at once. Sent to the Trash, the copy
        // stays (counted in `sum`) and only exiftool's file is extra (second review, 3).
        let need = sum + largest * (mode.removal == .trash ? 1 : 2) * max(1, workers)
        return (need > 0 ? need + need / 50 + 500_000_000 : 0, free)
    }

    /// Plan (or re-plan) into the manifest: verified rows stand; everything else is
    /// replaced by the current plan, so a regroup since the last run is honoured.
    /// First, finish what a crash interrupted: a file moved into place but not yet
    /// recorded is recognised by its hash, and half-written files are swept away.
    static func prepare(_ c: Catalog, root: String) {
        reconcile(c, root: root)
        retire(c, root: root)
        let items = plan(c)
        try? c.transaction {
            // Another library's written files are never dropped from here: `check`
            // refuses a second destination until the person lets the first go.
            let del = try c.prepare("""
                DELETE FROM output WHERE (root = ? AND state NOT IN ('verified','retiring'))
                                      OR (root != ? AND state NOT IN ('verified','committing','retiring'));
                """)
            del.bind(1, root).bind(2, root).done(); del.finalize()
            let st = try c.prepare("""
                INSERT OR IGNORE INTO output(file_id, cluster_id, role, source, target, root, state)
                VALUES(?,?,?,?,?,?,'planned');
                """)
            for i in items {
                st.bind(1, i.fileID).bind(2, i.clusterID).bind(3, i.role).bind(4, i.source)
                  .bind(5, i.target).bind(6, root).done(); st.reset()
            }
            st.finalize()
            // the content the row is about, so a rescan can find its file again
            try c.run("UPDATE output SET source_sha = (SELECT sha256 FROM file WHERE file.id = output.file_id) WHERE source_sha IS NULL;")
        }
    }

    /// A written file is removed only while the original it was made from is still on
    /// disk. Everything in this file that deletes from the clean library asks this
    /// first: after a move, or once a card has been wiped, the written copy is the
    /// photograph.
    /// "Still on disk" means the same content at that path, not merely a file there:
    /// cameras reuse names, and after a move a new IMG_0001.JPG at the old path was
    /// taken for the original — and the only copy of the old one deleted (review 3, 1).
    static func originalExists(_ source: String, sha: String?) -> Bool {
        guard !source.isEmpty, let sha, FileManager.default.fileExists(atPath: source) else { return false }
        return Extractor.shaOfFile(source) == sha
    }

    /// Keep a row whose original is gone as an only copy: under a negative id, so the
    /// file id can be given to another file without the two being confused.
    private static func keepAsOnlyCopy(_ c: Catalog, _ id: Int) {
        guard id > 0 else { return }
        try? c.transaction {
            let st = try c.prepare("UPDATE output SET state = 'verified', file_id = (SELECT MIN(MIN(file_id), 0) - 1 FROM output) WHERE file_id = ?;")
            st.bind(1, id).done(); st.finalize()
        }
    }

    /// A verified row stands only while its file is still the copy to keep. After a
    /// keeper change or a regroup the old canonical would otherwise stay on disk and
    /// the new one be written beside it as `_2` (review finding 3). Such a file is
    /// set aside under `.photomerge-retired`, which frees its name, and is removed by
    /// `settle` only once its replacement has been written and verified — before
    /// this it was deleted first, and a failed write left the photograph out of the
    /// library (audit D9). A file changed since it was written is left alone and its
    /// row goes, so it is never counted. A file is never removed because its original
    /// has gone: that is not a keeper change.
    static func retire(_ c: Catalog, root: String) {
        let fm = FileManager.default
        // A row whose file id or path no longer matches — a rescan gave the file a new
        // id, a source was renamed — is re-attached to the file that now carries the
        // same content, so the copy already written stays accounted for (review round
        // 2, R3).
        var moved: [(Int, String?, String, String)] = []
        if let st = try? c.prepare("""
            SELECT o.file_id, o.source_sha, o.state, o.target FROM output o
            WHERE o.root = ?
              AND NOT EXISTS (SELECT 1 FROM file f WHERE f.id = o.file_id AND f.path = o.source
                              AND (o.source_sha IS NULL OR f.sha256 IS NULL OR f.sha256 = o.source_sha));
            """) {
            st.bind(1, root)
            while st.step() { moved.append((st.int(0), st.text(1), st.text(2) ?? "", st.text(3) ?? "")) }
            st.finalize()
        }
        for (id, sha, state, target) in moved {
            var newID: Int? = nil, newPath: String? = nil
            if let sha, let st = try? c.prepare("""
                SELECT f.id, f.path FROM file f WHERE f.sha256 = ?
                  AND NOT EXISTS (SELECT 1 FROM output o WHERE o.file_id = f.id) ORDER BY f.id LIMIT 1;
                """) {
                st.bind(1, sha)
                if st.step() { newID = st.int(0); newPath = st.text(1) }
                st.finalize()
            }
            if let newID, let newPath {
                try? c.transaction {
                    let st = try c.prepare("UPDATE output SET file_id = ?, source = ? WHERE file_id = ?;")
                    st.bind(1, newID).bind(2, newPath).bind(3, id).done(); st.finalize()
                }
            } else if state == "verified" || state == "committing" {
                // The original is no longer in the catalog — deleted to free a card, moved
                // into this library, on a drive that is away, in a folder that could not
                // be read. The copy written here may now be the only one: it is never
                // removed (audit D1; this branch used to delete the file).
                keepAsOnlyCopy(c, id)
            } else if state == "retiring" {
                // set aside, and now the only copy: back under a plain name first, or it
                // stayed in the library as `.photomerge-retired` for good (second review, 6)
                if unretire(c, root: root, id: id, target: target) { keepAsOnlyCopy(c, id) }
            } else {
                // planned or failed: nothing was written, so there is nothing to keep —
                // kept, it was counted as a library file with no file behind it (second review, 4)
                forget(c, id)
            }
        }
        // A copy set aside whose file is the one to keep again — the person changed
        // their mind, or the run that would have replaced it was stopped: it goes back
        // under a plain name. Left as it was, it could never be written again and the
        // photograph had no visible file (review 3, 6).
        var again: [(Int, String)] = []
        if let st = try? c.prepare("""
            SELECT o.file_id, o.target FROM output o
            WHERE o.root = ? AND o.state = 'retiring'
              AND EXISTS (SELECT 1 FROM member m WHERE m.file_id = o.file_id AND m.role IN ('canonical','companion'));
            """) {
            st.bind(1, root)
            while st.step() { again.append((st.int(0), st.text(1) ?? "")) }
            st.finalize()
        }
        for (id, target) in again { unretire(c, root: root, id: id, target: target) }

        var stale: [(Int, String, String?, String, String?)] = []
        if let st = try? c.prepare("""
            SELECT o.file_id, o.target, o.written_sha, o.source, o.source_sha FROM output o
            WHERE o.root = ? AND o.state = 'verified' AND o.file_id > 0
              AND NOT EXISTS (SELECT 1 FROM member m WHERE m.file_id = o.file_id AND m.role IN ('canonical','companion'));
            """) {
            st.bind(1, root)
            while st.step() { stale.append((st.int(0), st.text(1) ?? "", st.text(2), st.text(3) ?? "", st.text(4))) }
            st.finalize()
        }
        for (id, target, sha, source, sourceSha) in stale {
            let path = (root as NSString).appendingPathComponent(target)
            guard fm.fileExists(atPath: path), let sha, Extractor.shaOfFile(path) == sha else {
                forget(c, id); continue                       // gone, or changed since: not ours to manage
            }
            guard originalExists(source, sha: sourceSha) else { keepAsOnlyCopy(c, id); continue }
            var aside = retiredPath(path), k = 2
            while fm.fileExists(atPath: aside) {
                aside = retiredPath(path).replacingOccurrences(of: retiredMarker, with: retiredMarker + "-\(k)"); k += 1
            }
            // recorded first: a crash between the two leaves a row `reconcile` can finish
            setState(c, id, "retiring", target: String(aside.dropFirst(root.count + 1)))
            // not set aside after all: it stays what it was, under its own name — `settle`
            // would otherwise find nothing at the new name and forget a file still in the
            // library (second review, 8)
            if (try? fm.moveItem(atPath: path, toPath: aside)) == nil {
                setState(c, id, "verified", target: target)
            }
        }
    }

    /// The name a set-aside copy had before: `x.photomerge-retired.jpg` and
    /// `x.photomerge-retired-2.jpg` were both `x.jpg`.
    static func plainName(_ aside: String) -> String {
        aside.replacingOccurrences(of: #"\.photomerge-retired(-\d+)?"#, with: "", options: .regularExpression)
    }

    /// Put a set-aside copy back under a plain, free name and count it as written.
    @discardableResult
    private static func unretire(_ c: Catalog, root: String, id: Int, target: String) -> Bool {
        let fm = FileManager.default
        let aside = (root as NSString).appendingPathComponent(target)
        guard fm.fileExists(atPath: aside) else { forget(c, id); return false }
        let plain = plainName(aside)
        var dest = plain, k = 2
        while fm.fileExists(atPath: dest) {
            dest = (plain as NSString).deletingPathExtension + "_\(k)." + (plain as NSString).pathExtension; k += 1
        }
        guard renamex_np(aside, dest, UInt32(RENAME_EXCL)) == 0 else { return false }
        setState(c, id, "verified", target: String(dest.dropFirst(root.count + 1)))
        return true
    }

    /// After a run: a copy set aside goes once the photograph it held has a verified
    /// file in the library again, it is still exactly as written, and its original is
    /// still on disk. Otherwise it waits — it is still a copy of the photograph.
    @discardableResult
    static func settle(_ c: Catalog, root: String) -> Int {
        var rows: [(Int, String, String?, String, String?)] = []
        if let st = try? c.prepare("SELECT file_id, target, written_sha, source, source_sha FROM output WHERE root = ? AND state = 'retiring';") {
            st.bind(1, root)
            while st.step() { rows.append((st.int(0), st.text(1) ?? "", st.text(2), st.text(3) ?? "", st.text(4))) }
            st.finalize()
        }
        var held = 0
        for (id, target, sha, source, sourceSha) in rows {
            let path = (root as NSString).appendingPathComponent(target)
            guard FileManager.default.fileExists(atPath: path) else { forget(c, id); continue }
            var replaced = false
            if let st = try? c.prepare("""
                SELECT 1 FROM member mine
                JOIN member k ON k.cluster_id = mine.cluster_id AND k.role = 'canonical'
                JOIN output o ON o.file_id = k.file_id AND o.state = 'verified' AND o.root = ?
                WHERE mine.file_id = ? LIMIT 1;
                """) {
                st.bind(1, root).bind(2, id)
                replaced = st.step()
                st.finalize()
            }
            guard replaced else { held += 1; continue }
            guard let sha, Extractor.shaOfFile(path) == sha else { forget(c, id); continue }   // changed since: the person's now
            // Its original has gone — moved, or deleted: these bytes may exist nowhere
            // else, so the copy stays, under a plain name, as an only copy.
            guard originalExists(source, sha: sourceSha) else {
                if unretire(c, root: root, id: id, target: target) { keepAsOnlyCopy(c, id) }
                continue
            }
            try? FileManager.default.removeItem(atPath: path)
            forget(c, id)
        }
        return held
    }

    /// A row is marked `committing`, with its final name and hash, before its file is
    /// moved into place. After a crash, such a row whose file is there and matches is
    /// verified; otherwise it is replanned. Without this, a file moved in just before a
    /// crash was written again beside itself as `_2`, and Undo never knew the first.
    static func reconcile(_ c: Catalog, root: String) {
        let fm = FileManager.default
        var rows: [(Int, String, String?)] = []
        if let st = try? c.prepare("SELECT file_id, target, written_sha FROM output WHERE root = ? AND state = 'committing';") {
            st.bind(1, root)
            while st.step() { rows.append((st.int(0), st.text(1) ?? "", st.text(2))) }
            st.finalize()
        }
        for (id, target, sha) in rows {
            let path = (root as NSString).appendingPathComponent(target)
            if fm.fileExists(atPath: path), Extractor.shaOfFile(path) == sha {
                record(c, id, state: "verified", target: target, sha: sha)
            } else {
                record(c, id, state: "planned")
            }
        }
        // a copy recorded as set aside whose rename never happened: finish it
        rows.removeAll()
        if let st = try? c.prepare("SELECT file_id, target, written_sha FROM output WHERE root = ? AND state = 'retiring';") {
            st.bind(1, root)
            while st.step() { rows.append((st.int(0), st.text(1) ?? "", st.text(2))) }
            st.finalize()
        }
        for (id, target, sha) in rows {
            let aside = (root as NSString).appendingPathComponent(target)
            if fm.fileExists(atPath: aside) { continue }
            let plain = plainName(aside)
            if fm.fileExists(atPath: plain), Extractor.shaOfFile(plain) == sha { try? fm.moveItem(atPath: plain, toPath: aside) }
            else { forget(c, id) }
        }
        // `.photomerge-partial` is this app's own marker: nothing else makes such a file
        if let walk = fm.enumerator(atPath: root) {
            for case let rel as String in walk where rel.contains(partialMarker) {
                try? fm.removeItem(atPath: (root as NSString).appendingPathComponent(rel))
            }
        }
    }

    /// Take an original away once its clean copy is verified: to the Trash, recorded
    /// so it can be put back, or for good.
    private static func release(_ c: Catalog, root: String, dest: String, fileID: Int, source: String, sha: String?,
                                removal: Removal, trash: (URL) throws -> URL) throws {
        // Whatever led here, the file about to be removed must not be the written
        // copy itself, nor anything inside the library.
        if let a = fileKey(source), a == fileKey(dest) { throw Refusal.insideSource(source) }
        if (resolved(source) + "/").hasPrefix(resolved(root) + "/") { throw Refusal.insideSource(source) }
        switch removal {
        case .delete:
            try FileManager.default.removeItem(atPath: source)
        case .trash:
            Tidy.note(c, fileID: fileID, sha: sha, original: source, trashPath: "")
            do {
                let dest = try trash(URL(fileURLWithPath: source))
                Tidy.note(c, fileID: fileID, sha: sha, original: source, trashPath: dest.path)
            } catch { Tidy.forget(c, fileID); throw error }
        }
    }

    /// Write everything not yet verified. Resumable: stop or crash at any point and
    /// run again; a half-written file is only ever a `.photomerge-partial`.
    static func run(_ c: Catalog, root givenRoot: String, options: Options = Options(), mode: Mode = .copy,
                    replacing: Bool = false, workers: Int,
                    stop: Ingest.Stop = Ingest.Stop(),
                    trash: @escaping (URL) throws -> URL = Tidy.systemTrashItem,
                    trashFolder: @escaping (URL) -> URL? = Tidy.systemTrash,
                    progress: @escaping (Int, Int) -> Void = { _, _ in }) throws -> Report {
        // One spelling of the root — no trailing slash, no "..": relative paths are
        // cut from it, and the manifest compares it as text (review finding 22).
        let root = canonicalRoot(givenRoot)
        try check(c, root: root, replacing: replacing)
        guard ExifTool.locate() != nil else { throw Refusal.noWriter }
        let (need, free) = space(c, root: root, options: options, mode: mode, workers: workers)
        guard need <= free else {
            throw mode.move ? Refusal.noSpaceToMove(need: need, free: free, viaTrash: mode.removal == .trash)
                            : Refusal.noSpace(need: need, free: free)
        }
        if replacing { forgetOtherLibraries(c, root: root) }
        prepare(c, root: root)

        var report = Report()
        let lock = NSLock()
        let fm = FileManager.default

        if mode.move {
            // The extra copies first: that is the space the merge gives back, and what
            // the rest of the run works in.
            // Only the identical ones here: a look-alike waits until its kept copy is in
            // the library, verified.
            report.extras = Tidy.run(c, removal: mode.removal, identicalOnly: true, rewriting: true,
                                     holdEvidence: true, stop: stop, trash: trash, trashFolder: trashFolder)
            // Originals whose clean copy was verified earlier — by a copy made before
            // moving was chosen, or by a run that stopped between the two steps.
            var done: [(Int, String, String, String?, String?)] = []
            if let st = try? c.prepare("""
                SELECT o.file_id, o.source, o.target, o.written_sha, o.source_sha FROM output o
                WHERE o.root = ? AND o.state = 'verified' AND o.file_id > 0;
                """) {
                st.bind(1, root)
                while st.step() { done.append((st.int(0), st.text(1) ?? "", st.text(2) ?? "", st.text(3), st.text(4))) }
                st.finalize()
            }
            for (id, source, target, written, sourceSha) in done {
                if stop.isSet { break }
                guard fm.fileExists(atPath: source) else { continue }
                if Tidy.isInsidePhotosLibrary(source) { report.leftInPhotos += 1; continue }
                let dest = (root as NSString).appendingPathComponent(target)
                guard let written, Extractor.shaOfFile(dest) == written,
                      let sourceSha, Extractor.shaOfFile(source) == sourceSha else { report.notReleased += 1; continue }
                let size = ((try? fm.attributesOfItem(atPath: source))?[.size] as? Int) ?? 0
                do { try release(c, root: root, dest: dest, fileID: id, source: source, sha: sourceSha, removal: mode.removal, trash: trash)
                     report.released += 1; report.releasedBytes += size }
                catch { report.notReleased += 1 }
            }
        }

        let jobs = jobs(c, """
            SELECT o.file_id, o.source, o.target, \(jobColumns("o.cluster_id"))
            FROM output o JOIN file f ON f.id = o.file_id
            LEFT JOIN resolution r ON r.cluster_id = o.cluster_id
            WHERE o.state = 'planned' AND o.root = ? ORDER BY o.target;
            """) { $0.bind(1, root) }
        report.planned = jobs.count
        report.alreadyDone = c.scalarInt("SELECT COUNT(*) FROM output WHERE state='verified';")
        let n = max(1, min(workers, max(1, jobs.count)))

        DispatchQueue.concurrentPerform(iterations: jobs.isEmpty ? 0 : n) { slot in
            let et = try? ExifTool()
            var i = slot
            while i < jobs.count {
                if stop.isSet { break }
                let j = jobs[i]; i += n
                let final = (root as NSString).appendingPathComponent(j.target)
                let partial = partialPath(final)
                func fail(_ why: String) {
                    try? fm.removeItem(atPath: partial)
                    record(c, j.fileID, state: "failed", error: why)
                    lock.lock(); report.failed += 1; report.failures.append((j.source, why))
                    let d = report.written + report.moved + report.failed; lock.unlock()
                    progress(d, jobs.count)
                }
                /// A name nobody has: never overwrite; a target taken since planning takes the next suffix.
                func freeName() -> String {
                    var dest = final, k = 2
                    while fm.fileExists(atPath: dest) {
                        let e = (final as NSString).pathExtension
                        dest = ((final as NSString).deletingPathExtension) + "_\(k)." + e; k += 1
                    }
                    return dest
                }
                guard fm.fileExists(atPath: j.source) else { fail(L("the source file is gone")); continue }
                do {
                    try fm.createDirectory(atPath: (final as NSString).deletingLastPathComponent,
                                           withIntermediateDirectories: true)
                } catch { fail(L("could not create its folder: \(error.localizedDescription)")); continue }
                let t = j.tags(options)
                let mayLeave = mode.move && !Tidy.isInsidePhotosLibrary(j.source)

                // Moving a file that needs nothing written into it: rename it into place.
                // Nothing is copied, so nothing can run out; on another disk the rename
                // is refused and the file takes the copy path below.
                if mayLeave, t.isEmpty {
                    guard let own = Extractor.shaOfFile(j.source), own == j.sha else {
                        fail(L("it has changed since it was read")); continue
                    }
                    var renamed = false, crossDisk = false, problem: String? = nil
                    for _ in 0..<50 {
                        let dest = freeName()
                        let rel = String(dest.dropFirst(root.count + 1))
                        record(c, j.fileID, state: "committing", target: rel, sha: own)
                        if renamex_np(j.source, dest, UInt32(RENAME_EXCL)) == 0 {
                            Crash.point("act.moved")
                            if let instant = j.instant {
                                try? fm.setAttributes([.modificationDate: Date(timeIntervalSince1970: instant)], ofItemAtPath: dest)
                            }
                            record(c, j.fileID, state: "verified", target: rel, sha: own)
                            renamed = true; break
                        }
                        if errno == EEXIST { continue }                // taken this instant: next name
                        if errno == EXDEV || errno == ENOTSUP { crossDisk = true } else { problem = String(cString: strerror(errno)) }
                        break
                    }
                    if renamed {
                        lock.lock(); report.moved += 1; let d = report.written + report.moved + report.failed; lock.unlock()
                        progress(d, jobs.count); continue
                    }
                    guard crossDisk else { fail(L("could not be moved: \(problem ?? "no free name")")); continue }
                    record(c, j.fileID, state: "planned")
                }

                do {
                    try? fm.removeItem(atPath: partial)                 // a leftover from a crash
                    // exiftool's own working file, if the run before was killed while it
                    // wrote: left in place, exiftool refuses to write this file again
                    try? fm.removeItem(atPath: partial + "_exiftool_tmp")
                    try fm.copyItem(atPath: j.source, toPath: partial)  // an APFS clone when it can be
                } catch { fail(L("could not copy: \(error.localizedDescription)")); continue }

                if !t.isEmpty {
                    guard let et else { fail(L("exiftool did not start")); continue }
                    do { try et.write(partial, t, extra: j.isVideo ? ["-api", "QuickTimeUTC=1"] : []) }
                    catch { fail(L("writing metadata failed: \(error)")); continue }
                }

                // verify against the same definition of identity the grouping used
                guard let back = Extractor.extract(URL(fileURLWithPath: partial), isImage: !j.isVideo) else {
                    fail(L("the written file cannot be read back")); continue
                }
                if t.isEmpty {
                    guard back.sha256 == j.sha else { fail(L("the copy differs from the original")); continue }
                } else if j.isVideo {
                    guard let d0 = j.duration, let d1 = back.duration, abs(d0 - d1) < 0.05,
                          back.frames == j.frames else { fail(L("the written video's frames differ")); continue }
                } else {
                    guard back.pixelHash == j.pixel else { fail(L("the written image's pixels differ")); continue }
                    if let want = t["EXIF:DateTimeOriginal"], back.capturedAt != want {
                        fail(L("the date did not take: read back \(back.capturedAt ?? "nothing")")); continue
                    }
                }
                if let instant = j.instant {
                    try? fm.setAttributes([.modificationDate: Date(timeIntervalSince1970: instant)], ofItemAtPath: partial)
                }
                let dest = freeName()
                let rel = String(dest.dropFirst(root.count + 1))
                record(c, j.fileID, state: "committing", target: rel, sha: back.sha256)
                do { try fm.moveItem(atPath: partial, toPath: dest) }
                catch { fail(L("could not move into place: \(error.localizedDescription)")); continue }
                Crash.point("act.moved")
                record(c, j.fileID, state: "verified", target: rel, sha: back.sha256)

                // The copy is in place and verified; only now may its original go — and
                // only if it is still the file that was read.
                var freed = 0, stuck = false, inPhotos = false
                if mode.move {
                    if !mayLeave { inPhotos = true }
                    else if Extractor.shaOfFile(j.source) == j.sha {
                        do { try release(c, root: root, dest: dest, fileID: j.fileID, source: j.source, sha: j.sha, removal: mode.removal, trash: trash)
                             Crash.point("act.released")
                             freed = j.size }
                        catch { stuck = true }
                    } else { stuck = true }
                }
                lock.lock()
                report.written += 1
                if freed > 0 { report.released += 1; report.releasedBytes += freed }
                if stuck { report.notReleased += 1 }
                if inPhotos { report.leftInPhotos += 1 }
                let d = report.written + report.moved + report.failed; lock.unlock()
                progress(d, jobs.count)
            }
        }
        if mode.move, !stop.isSet {
            // identical extras that held a date or place of their own: written into the
            // kept copy now, so they may go — each once that copy is verified in the library
            let held = Tidy.run(c, removal: mode.removal, identicalOnly: true, rewriting: true,
                                requireKeptInLibrary: true, heldOnly: true,
                                stop: stop, trash: trash, trashFolder: trashFolder)
            report.extras.moved += held.moved; report.extras.bytes += held.bytes
            report.extras.skipped += held.skipped; report.extras.reasons += held.reasons
            if mode.lookAlikes {
                let more = Tidy.run(c, removal: mode.removal, rewriting: true, lookAlikesOnly: true,
                                    requireKeptInLibrary: true, stop: stop, trash: trash, trashFolder: trashFolder)
                report.extras.moved += more.moved; report.extras.bytes += more.bytes
                report.extras.skipped += more.skipped; report.extras.reasons += more.reasons
                report.extras.left = 0; report.extras.leftBytes = 0
            } else {
                park(c, root: root, stop: stop, into: &report)
            }
        }
        report.heldBack = settle(c, root: root)
        report.onlyCopies = onlyCopies(c)
        report.stopped = stop.isSet
        return report
    }

    /// Where look-alikes go when the person has not said to remove them.
    static func parkFolder(_ root: String) -> String { root + " look-alikes to check" }   // i18n: keep

    /// A move without "also remove look-alikes" still has to empty the folders it is
    /// moving out of: left there, a look-alike loses its kept copy at the next
    /// analysis and would enter the library as a photograph of its own (review 3, 5).
    /// So each is moved — never deleted — to a folder beside the library, named after
    /// the photograph it resembles, for the person to look through. Only once that
    /// photograph is in the library, verified; nothing leaves a Photos library.
    static func park(_ c: Catalog, root: String, stop: Ingest.Stop, into report: inout Report) {
        let fm = FileManager.default
        let folder = parkFolder(root)
        for cand in Tidy.plan(c, rewriting: true).candidates where !cand.identical {
            if stop.isSet { break }
            guard let kept = Tidy.keptInLibrary(c, cand.keptID),
                  fm.fileExists(atPath: cand.path), Extractor.shaOfFile(cand.path) == cand.sha else { continue }
            report.parkFolder = folder
            let stem = ((kept as NSString).lastPathComponent as NSString).deletingPathExtension
            let name = stem + " ~ " + (cand.path as NSString).lastPathComponent
            do { try fm.createDirectory(atPath: folder, withIntermediateDirectories: true) } catch { continue }
            var dest = (folder as NSString).appendingPathComponent(name), k = 2, done = false
            for _ in 0..<50 {
                while fm.fileExists(atPath: dest) {
                    dest = (folder as NSString).appendingPathComponent((name as NSString).deletingPathExtension + " \(k)." + (name as NSString).pathExtension); k += 1
                }
                // recorded first: a crash after this leaves a row Undo can settle either way
                noteParked(c, dest, original: cand.path, root: root, sha: cand.sha, partner: cand.keptID)
                if renamex_np(cand.path, dest, UInt32(RENAME_EXCL)) == 0 { done = true; break }
                if errno == EEXIST { continue }
                if errno == EXDEV || errno == ENOTSUP {
                    // another disk: copy, check the copy, and only then remove the original
                    let part = partialPath(dest)
                    try? fm.removeItem(atPath: part)
                    if (try? fm.copyItem(atPath: cand.path, toPath: part)) != nil, Extractor.shaOfFile(part) == cand.sha,
                       renamex_np(part, dest, UInt32(RENAME_EXCL)) == 0 {
                        try? fm.removeItem(atPath: cand.path); done = true
                    } else { try? fm.removeItem(atPath: part) }
                }
                break
            }
            if done { report.parked += 1; report.parkedBytes += cand.bytes }
        }
        report.extras.left = max(0, report.extras.left - report.parked)
        report.extras.leftBytes = max(0, report.extras.leftBytes - report.parkedBytes)
    }

    /// `partner`: the file id of the photograph it resembles, whose original — path and
    /// content — is recorded with it.
    static func noteParked(_ c: Catalog, _ path: String, original: String, root: String, sha: String?, partner: Int) {
        try? c.transaction {
            let st = try c.prepare("""
                INSERT OR REPLACE INTO parked(path, original, root, sha, partner, partner_sha, at)
                SELECT ?, ?, ?, ?, f.path, f.sha256, ? FROM file f WHERE f.id = ?;
                """)
            st.bind(1, path).bind(2, original).bind(3, canonicalRoot(root)).bind(4, sha)
              .bind(5, Date().timeIntervalSince1970).bind(6, partner).done(); st.finalize()
        }
    }

    /// Put parked look-alikes back where they came from — each only while it is still
    /// the same file, nothing has taken its old place, and the photograph it resembles
    /// is back in its folder too. Without that partner a look-alike back in the folders
    /// would be read as a photograph of its own and copied in at the next save (review
    /// 3, 5). Whatever cannot go back stays parked, and its record with it.
    static func unpark(_ c: Catalog, root givenRoot: String, stop: Ingest.Stop) -> (back: Int, left: Int) {
        let root = canonicalRoot(givenRoot), fm = FileManager.default
        var rows: [(String, String, String?, String?, String?)] = []
        if let st = try? c.prepare("SELECT path, original, sha, partner, partner_sha FROM parked WHERE root = ?;") {
            st.bind(1, root)
            while st.step() { rows.append((st.text(0) ?? "", st.text(1) ?? "", st.text(2), st.text(3), st.text(4))) }
            st.finalize()
        }
        var back = 0, left = 0
        func drop(_ p: String) {
            try? c.transaction { let st = try c.prepare("DELETE FROM parked WHERE path = ?;"); st.bind(1, p).done(); st.finalize() }
        }
        for (path, original, sha, partner, partnerSha) in rows {
            if stop.isSet { break }
            guard fm.fileExists(atPath: path) else {
                // never moved (a crash before the rename), or the person dealt with it
                drop(path); continue
            }
            guard let partner, originalExists(partner, sha: partnerSha),
                  !fm.fileExists(atPath: original), Extractor.shaOfFile(path) == sha else { left += 1; continue }
            try? fm.createDirectory(atPath: (original as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
            if renamex_np(path, original, UInt32(RENAME_EXCL)) == 0 { back += 1; drop(path); continue }
            // parked from another disk: copy back, check the copy, and only then remove
            // the parked file (second review, 5)
            if errno == EXDEV || errno == ENOTSUP {
                let part = partialPath(original)
                try? fm.removeItem(atPath: part)
                if (try? fm.copyItem(atPath: path, toPath: part)) != nil, Extractor.shaOfFile(part) == sha,
                   renamex_np(part, original, UInt32(RENAME_EXCL)) == 0 {
                    try? fm.removeItem(atPath: path); back += 1; drop(path); continue
                }
                try? fm.removeItem(atPath: part)
            }
            left += 1
        }
        let folder = parkFolder(root)
        if (try? fm.contentsOfDirectory(atPath: folder))?.filter({ !$0.hasPrefix(".") }).isEmpty == true {
            try? fm.removeItem(atPath: folder)
        }
        return (back, left)
    }

    static func record(_ c: Catalog, _ fileID: Int, state: String, error: String? = nil,
                       target: String? = nil, sha: String? = nil) {
        try? c.transaction {
            let st = try c.prepare("""
                UPDATE output SET state=?, error=?, target=COALESCE(?, target), written_sha=?,
                    verified_at=CASE WHEN ?='verified' THEN ? ELSE NULL END
                WHERE file_id=?;
                """)
            st.bind(1, state).bind(2, error).bind(3, target).bind(4, sha)
              .bind(5, state).bind(6, Date().timeIntervalSince1970).bind(7, fileID).done()
            st.finalize()
        }
    }

    /// Change a row's state and name, leaving what was recorded when it was written.
    private static func setState(_ c: Catalog, _ fileID: Int, _ state: String, target: String) {
        try? c.transaction {
            let st = try c.prepare("UPDATE output SET state = ?, target = ? WHERE file_id = ?;")
            st.bind(1, state).bind(2, target).bind(3, fileID).done(); st.finalize()
        }
    }

    // MARK: undo

    struct UndoReport { var removed = 0, keptChanged = 0, missing = 0, onlyCopies = 0, movedBack = 0
                        var unparked = 0, stillParked = 0 }

    /// Remove what was written — only files that are still exactly what was written,
    /// and only while the original each was made from is still on disk. A file changed
    /// since (edited, re-tagged) is left alone and reported. One whose original is gone
    /// is the photograph now: if it was moved here unchanged it is moved back to where
    /// it came from; otherwise it stays, and is reported.
    static func undo(_ c: Catalog, root givenRoot: String, stop: Ingest.Stop = Ingest.Stop(),
                     progress: (Int, Int) -> Void = { _, _ in }) -> UndoReport {
        let root = canonicalRoot(givenRoot)
        var r = UndoReport()
        var rows: [(Int, String, String?, String, String?)] = []
        // `committing`: moved into place by a run that crashed before recording it
        if let st = try? c.prepare("SELECT file_id, target, written_sha, source, source_sha FROM output WHERE root = ? AND state IN ('verified','committing','retiring');") {
            st.bind(1, root)
            while st.step() { rows.append((st.int(0), st.text(1) ?? "", st.text(2), st.text(3) ?? "", st.text(4))) }
            st.finalize()
        }
        let fm = FileManager.default
        var dirs = Set<String>()
        for (n, (id, target, sha, source, sourceSha)) in rows.enumerated() {
            if stop.isSet { return r }                 // what is left stays recorded; Undo again continues
            progress(n, rows.count)
            let path = (root as NSString).appendingPathComponent(target)
            guard fm.fileExists(atPath: path) else { r.missing += 1; forget(c, id); continue }
            // A row whose original left the catalog (a negative id) is still tried: a
            // file moved here unchanged goes back where it came from. Before, a move that
            // was stopped and continued left every photo of its first run in the library
            // (second review, 1). Removal itself still needs the original on disk.
            guard Extractor.shaOfFile(path) == sha else { r.keptChanged += 1; continue }
            if originalExists(source, sha: sourceSha) {
                try? fm.removeItem(atPath: path)
                r.removed += 1
            } else if sha != nil, sha == sourceSha, !fm.fileExists(atPath: source) {
                // the same bytes as the original, which is not where it was: put it back
                do {
                    try fm.createDirectory(atPath: (source as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
                    try fm.moveItem(atPath: path, toPath: source)
                    r.movedBack += 1
                } catch { r.onlyCopies += 1; continue }
            } else { r.onlyCopies += 1; continue }
            dirs.insert((path as NSString).deletingLastPathComponent)
            forget(c, id)
        }
        try? c.transaction { let st = try c.prepare("DELETE FROM output WHERE root = ? AND state NOT IN ('verified','committing','retiring');")
                             st.bind(1, root).done(); st.finalize() }
        if let walk = fm.enumerator(atPath: root) {
            for case let rel as String in walk where rel.contains(partialMarker) {
                let p = (root as NSString).appendingPathComponent(rel)
                try? fm.removeItem(atPath: p); dirs.insert((p as NSString).deletingLastPathComponent)
            }
        }
        // tidy the folders that are now empty, deepest first; never the root itself
        for d in dirs.sorted(by: { $0.count > $1.count }) {
            var cur = d
            while cur.count > root.count, (try? fm.contentsOfDirectory(atPath: cur))?.isEmpty == true {
                try? fm.removeItem(atPath: cur); cur = (cur as NSString).deletingLastPathComponent
            }
        }
        // look-alikes set aside by the move go back where they were (found on real
        // photographs: Undo left 113 of them in the parked folder)
        (r.unparked, r.stillParked) = unpark(c, root: root, stop: stop)
        return r
    }

    /// Files in the clean library whose originals are no longer in the catalog.
    static func onlyCopies(_ c: Catalog) -> Int {
        c.scalarInt("SELECT COUNT(*) FROM output WHERE file_id < 0 AND state = 'verified';")
    }

    private static func forget(_ c: Catalog, _ id: Int) {
        try? c.transaction { let st = try c.prepare("DELETE FROM output WHERE file_id = ?;")
                             st.bind(1, id).done(); st.finalize() }
    }

    // MARK: summary, before anything is written

    struct Summary: Equatable {
        var photographs = 0, files = 0, clips = 0, undated = 0, inUTC = 0
        var datesFilled = 0        // a date written into a file that had none inside it
        var placesRead = 0         // a place written from a sidecar: read, not inferred
        var placesWorkedOut = 0    // a place written that was inferred
        var zonesWorkedOut = 0     // an offset written that was inferred
        var bytes = 0
        var sample: [String] = []
        /// One real rename, to show what happens to names: `IMG_0001.JPG` and the
        /// path it gets. Empty when no photo has a date to be named by.
        var exampleFrom = "", exampleTo = ""
    }

    static func summary(_ c: Catalog, options: Options) -> Summary {
        let items = plan(c)
        var s = Summary()
        s.files = items.count
        s.clips = items.filter { $0.role == "companion" }.count
        s.photographs = s.files - s.clips
        s.undated = items.filter { $0.target.hasPrefix("Undated/") }.count
        s.inUTC = items.filter { $0.target.contains("Z.") }.count
        s.sample = Array(items.prefix(8).map(\.target))
        if let e = items.first(where: { $0.role == "canonical" && !$0.target.hasPrefix("Undated/") }) {
            s.exampleFrom = (e.source as NSString).lastPathComponent; s.exampleTo = e.target
        }
        s.bytes = c.scalarInt("""
            SELECT COALESCE(SUM(f.size),0) FROM member m JOIN file f ON f.id = m.file_id
            WHERE m.role IN ('canonical','companion');
            """)
        let canon = "FROM member m JOIN file f ON f.id = m.file_id JOIN resolution r ON r.cluster_id = m.cluster_id WHERE m.role = 'canonical'"
        s.datesFilled = c.scalarInt("SELECT COUNT(*) \(canon) AND f.captured_at IS NULL AND r.local_time IS NOT NULL AND r.time_source NOT LIKE 'mtime%' AND r.time_source NOT LIKE '%shown in UTC';")
        s.placesRead = c.scalarInt("SELECT COUNT(*) \(canon) AND f.lat IS NULL AND r.place_source = 'sidecar GPS';")
        if options.writePlaces {
            s.placesWorkedOut = c.scalarInt("SELECT COUNT(*) \(canon) AND f.lat IS NULL AND r.lat IS NOT NULL AND r.place_source NOT IN ('measured','sidecar GPS','none');")
        }
        if options.writeInferredZones {
            s.zonesWorkedOut = c.scalarInt("SELECT COUNT(*) \(canon) AND f.utc_offset IS NULL AND r.utc_offset IS NOT NULL AND r.zone_source NOT IN ('tag','you chose it') AND r.zone_source NOT LIKE 'clock + %';")
        }
        return s
    }
}
