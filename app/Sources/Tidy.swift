import Foundation
import ImageIO
import CoreGraphics

/// Tidy in place: move the extra copies to the Trash, where they can be put back.
///
/// Three rules, each a way this could otherwise destroy a photograph:
///  1. Nothing inside a Photos library package (`*.photoslibrary`) is touched.
///     Moving a file out of `originals/` corrupts the library that owns it.
///  2. A duplicate is trashed only if its *kept* copy still exists and still has
///     the content the grouping saw — the last copy of a photograph is never moved.
///  3. A duplicate is trashed only if it is itself unchanged since it was read.
/// Every move is recorded, so it can be restored, file by file or all at once.
enum Tidy {

    struct Candidate: Equatable {
        let fileID: Int, path: String, sha: String?
        let keptPath: String, keptSha: String?
        let bytes: Int
        /// The same bytes as the kept copy: nothing is lost with it. False for a
        /// look-alike — resized, re-compressed, retouched — which a person confirms.
        var identical = true
        var keptID = 0
        /// Same size, and the same 64×64 grey fingerprint in a one-picture format. Not
        /// proof: a retouch or a colour change can share it (second review, 1), so such
        /// a copy counts as identical only once `samePixels` has compared every pixel.
        var maybeSamePixels = false
        /// It holds a date or a place outside its pixels — in its filename or a sidecar —
        /// that its kept copy does not. In a move that is written into the kept copy, so
        /// the extra may go, but only once that copy is in the library, verified (second
        /// review, 2: removed first, a stopped run left the date nowhere).
        var holdsEvidence = false
    }

    struct Plan: Equatable {
        var candidates: [Candidate] = []
        var inPhotosLibrary = 0          // refused: rule 1
        /// Refused: the extra carries a date, a place or a camera name that its kept
        /// copy does not. Tidying moves files and rewrites none, so that would leave
        /// the only record of it in the Trash (audit D5).
        var richer = 0
        var bytes: Int { candidates.reduce(0) { $0 + $1.bytes } }
    }

    static func isInsidePhotosLibrary(_ path: String) -> Bool {
        path.lowercased().contains(".photoslibrary/")
    }

    /// `rewriting`: the kept copy is about to be written with the group's date and
    /// place (a move into a clean library), so an extra that holds them is not the
    /// only record — it is offered, as a look-alike a person confirms, not refused.
    static func plan(_ c: Catalog, rewriting: Bool = false) -> Plan {
        var p = Plan()
        if let st = try? c.prepare("""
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
            """) {
            while st.step() {
                let path = st.text(1) ?? ""
                if isInsidePhotosLibrary(path) { p.inPhotosLibrary += 1; continue }
                let richer = st.int(6) != 0, evidence = st.int(10) != 0
                // tidying rewrites nothing: such an extra would be the only record (D5)
                if (richer || evidence) && !rewriting { p.richer += 1; continue }
                p.candidates.append(Candidate(fileID: st.int(0), path: path, sha: st.text(2),
                                              keptPath: st.text(3) ?? "", keptSha: st.text(4), bytes: st.int(5),
                                              identical: st.int(7) != 0 && !richer, keptID: st.int(8),
                                              maybeSamePixels: st.int(9) != 0 && !richer, holdsEvidence: evidence))
            }
            st.finalize()
        }
        return p
    }

    struct Report: Equatable { var moved = 0, skipped = 0, bytes = 0
                               /// The files this run moved, so one Undo puts back just these.
                               var movedIDs: [Int] = []
                               /// Look-alikes left where they are, for want of a person's word.
                               var left = 0, leftBytes = 0
                               var reasons: [String] = [] }

    /// The Trash a file on that volume goes to.
    static func systemTrash(_ u: URL) -> URL? {
        try? FileManager.default.url(for: .trashDirectory, in: .userDomainMask, appropriateFor: u, create: false)
    }

    /// Move a file to the system Trash; where it went.
    static func systemTrashItem(_ u: URL) throws -> URL {
        var out: NSURL?
        try FileManager.default.trashItem(at: u, resultingItemURL: &out)
        return (out as URL?) ?? u
    }

    /// Record a file sent to the Trash, with where it went left blank until known: a
    /// crash in between must not leave a file in the Trash that Restore forgot.
    /// Catalogs made by 1.0.0 could give a deleted file's id to a new file; a record
    /// already held under this id for another file is moved aside, not replaced
    /// (audit R7).
    static func note(_ c: Catalog, fileID: Int, sha: String?, original: String, trashPath: String) {
        try? c.transaction {
            let aside = try c.prepare("UPDATE trashed SET file_id = (SELECT MIN(MIN(file_id), 0) - 1 FROM trashed) WHERE file_id = ? AND original != ?;")
            aside.bind(1, fileID).bind(2, original).done(); aside.finalize()
            let st = try c.prepare("INSERT OR REPLACE INTO trashed(file_id, sha, original, trash_path, at) VALUES(?,?,?,?,?);")
            st.bind(1, fileID).bind(2, sha).bind(3, original).bind(4, trashPath)
              .bind(5, Date().timeIntervalSince1970).done(); st.finalize()
        }
    }

    /// `trash` moves a file and returns where it went — the system Trash by
    /// default; tests pass a folder of their own (and `trashFolder` naming it) so
    /// they never touch the real one.
    ///
    /// `removal: .delete` removes for good and records nothing: there is nothing to
    /// put back. `identicalOnly` leaves look-alikes where they are and counts them.
    static func run(_ c: Catalog,
                    removal: Act.Removal = .trash, identicalOnly: Bool = false, rewriting: Bool = false,
                    lookAlikesOnly: Bool = false, requireKeptInLibrary: Bool = false,
                    holdEvidence: Bool = false, heldOnly: Bool = false,
                    only: Set<Int>? = nil,
                    stop: Ingest.Stop = Ingest.Stop(),
                    trash: (URL) throws -> URL = systemTrashItem,
                    trashFolder: (URL) -> URL? = systemTrash,
                    progress: (Int, Int) -> Void = { _, _ in }) -> Report {
        reconcile(c, trashFolder: trashFolder)
        var r = Report()
        // `only`: one group's extras, from its own button
        let candidates = plan(c, rewriting: rewriting).candidates.filter { only?.contains($0.fileID) ?? true }
        var keptHash: [String: String?] = [:]      // a kept copy is checked once, not once per duplicate
        func keptInLibrary(_ id: Int) -> Bool { Tidy.keptInLibrary(c, id) != nil }
        for (n, cand) in candidates.enumerated() {
            if stop.isSet { break }
            progress(n, candidates.count)
            func skip(_ why: String) { r.skipped += 1; r.reasons.append("\((cand.path as NSString).lastPathComponent): \(why)") }
            // a later pass of the same run: what an earlier one removed is not news
            if lookAlikesOnly || heldOnly, !FileManager.default.fileExists(atPath: cand.path) { continue }
            if heldOnly, !cand.holdsEvidence { continue }
            if holdEvidence, cand.holdsEvidence, cand.identical || cand.maybeSamePixels { continue }   // after the writes
            if identicalOnly, !cand.identical {
                // the same fingerprint is a hint, not proof: every pixel is compared now
                let kept = FileManager.default.fileExists(atPath: cand.keptPath) ? cand.keptPath : Tidy.keptInLibrary(c, cand.keptID)
                guard cand.maybeSamePixels, let kept, samePixels(cand.path, kept) else {
                    if !heldOnly { r.left += 1; r.leftBytes += cand.bytes }
                    continue
                }
            }
            if lookAlikesOnly, cand.identical { continue }
            // A look-alike may hold the only date or place; those are written into the
            // kept copy, so it goes only once that copy is written and verified — removed
            // first, a failed write left the date nowhere (review 3, 4).
            if requireKeptInLibrary, !keptInLibrary(cand.keptID) { skip(L("its kept copy is not in the clean library yet")); continue }
            // Two names for one file — a hard link, a folder catalogued twice under
            // different spellings — are not two copies: removing "the extra" would
            // remove the photograph (audit D6).
            if let a = Act.fileKey(cand.path), a == Act.fileKey(cand.keptPath) { skip(L("it is the kept copy under another name")); continue }
            let kept = keptHash[cand.keptPath] ?? { let h = Extractor.shaOfFile(cand.keptPath); keptHash[cand.keptPath] = h; return h }()
            if kept == nil, FileManager.default.fileExists(atPath: cand.keptPath) == false, keptInLibrary(cand.keptID) {
                // gone from its folder because it is in the clean library, verified
            } else {
                guard let kept, kept == cand.keptSha else { skip(L("its kept copy is missing or has changed")); continue }
            }
            guard let own = Extractor.shaOfFile(cand.path) else { skip(L("it is already gone")); continue }
            guard own == cand.sha else { skip(L("it has changed since it was read")); continue }
            if removal == .delete {
                do { try FileManager.default.removeItem(atPath: cand.path); Crash.point("tidy.moved"); r.moved += 1; r.bytes += cand.bytes; r.movedIDs.append(cand.fileID) }
                catch { skip(L("could not be removed: \(error.localizedDescription)")) }
                continue
            }
            note(c, fileID: cand.fileID, sha: cand.sha, original: cand.path, trashPath: "")
            do {
                let dest = try trash(URL(fileURLWithPath: cand.path))
                Crash.point("tidy.moved")
                note(c, fileID: cand.fileID, sha: cand.sha, original: cand.path, trashPath: dest.path)
                r.moved += 1; r.bytes += cand.bytes; r.movedIDs.append(cand.fileID)
            } catch { forget(c, cand.fileID); skip(L("could not be moved: \(error.localizedDescription)")) }
        }
        return r
    }

    /// Every pixel the same, at the same size and orientation. Decoded in full: the
    /// fingerprint the catalog keeps is a 64×64 grey thumbnail, which a retouch or a
    /// colour change can leave unchanged.
    static func samePixels(_ a: String, _ b: String) -> Bool {
        func decode(_ p: String) -> (Data, Int)? {
            guard let src = CGImageSourceCreateWithURL(URL(fileURLWithPath: p) as CFURL, nil),
                  CGImageSourceGetCount(src) == 1,
                  let img = CGImageSourceCreateImageAtIndex(src, 0, [kCGImageSourceShouldCache: false] as CFDictionary)
            else { return nil }
            let props = CGImageSourceCopyPropertiesAtIndex(src, 0, nil) as? [CFString: Any]
            let orientation = props?[kCGImagePropertyOrientation] as? Int ?? 1
            let w = img.width, h = img.height
            var buf = Data(count: w * h * 4)
            let ok = buf.withUnsafeMutableBytes { raw -> Bool in
                guard let ctx = CGContext(data: raw.baseAddress, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                          space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                          bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return false }
                ctx.draw(img, in: CGRect(x: 0, y: 0, width: w, height: h))
                return true
            }
            return ok ? (buf, orientation * 1_000_000_000 + w * 30_000 + h) : nil
        }
        return autoreleasepool {
            guard let x = decode(a), let y = decode(b), x.1 == y.1 else { return false }
            return x.0 == y.0
        }
    }

    /// The kept copy as written into the clean library — its path there — if the file
    /// is still exactly as it was verified. Nil otherwise.
    static func keptInLibrary(_ c: Catalog, _ id: Int) -> String? {
        guard let st = try? c.prepare("SELECT root, target, written_sha FROM output WHERE file_id = ? AND state = 'verified';") else { return nil }
        defer { st.finalize() }
        st.bind(1, id)
        guard st.step(), let root = st.text(0), let target = st.text(1), let sha = st.text(2) else { return nil }
        let path = (root as NSString).appendingPathComponent(target)
        return Extractor.shaOfFile(path) == sha ? path : nil
    }

    struct RestoreReport: Equatable { var restored = 0, missing = 0, occupied = 0 }

    /// Put trashed copies back where they were — never over a file that has since
    /// taken the name. `only` restores just those files.
    static func restore(_ c: Catalog, only: Set<Int>? = nil, stop: Ingest.Stop = Ingest.Stop(),
                        trashFolder: (URL) -> URL? = systemTrash) -> RestoreReport {
        reconcile(c, trashFolder: trashFolder)
        var r = RestoreReport()
        var rows: [(Int, String, String)] = []
        if let st = try? c.prepare("SELECT file_id, original, trash_path FROM trashed ORDER BY at DESC;") {
            while st.step() { rows.append((st.int(0), st.text(1) ?? "", st.text(2) ?? "")) }
            st.finalize()
        }
        let fm = FileManager.default
        for (id, original, inTrash) in rows where only?.contains(id) ?? true {
            if stop.isSet { break }
            if fm.fileExists(atPath: original) { r.occupied += 1; continue }
            guard fm.fileExists(atPath: inTrash) else { r.missing += 1; forget(c, id); continue }
            do {
                try fm.createDirectory(atPath: (original as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
                try fm.moveItem(atPath: inTrash, toPath: original)
                forget(c, id); r.restored += 1
            } catch { r.missing += 1 }
        }
        return r
    }

    /// Settle rows a crash left without a Trash location: if the file never left,
    /// drop the row; if it did, find it in the Trash by its size and hash.
    static func reconcile(_ c: Catalog, trashFolder: (URL) -> URL?) {
        var rows: [(Int, String, String?, Int)] = []
        if let st = try? c.prepare("""
            SELECT t.file_id, t.original, t.sha, COALESCE(f.size, -1) FROM trashed t
            LEFT JOIN file f ON f.id = t.file_id WHERE t.trash_path = '';
            """) {
            while st.step() { rows.append((st.int(0), st.text(1) ?? "", st.text(2), st.int(3))) }
            st.finalize()
        }
        let fm = FileManager.default
        for (id, original, sha, size) in rows {
            if fm.fileExists(atPath: original) { forget(c, id); continue }
            guard let folder = trashFolder(URL(fileURLWithPath: original)),
                  let names = try? fm.contentsOfDirectory(atPath: folder.path) else { continue }
            let found = names.lazy.map { folder.appendingPathComponent($0).path }.first { p in
                ((try? fm.attributesOfItem(atPath: p)[.size] as? Int) ?? -2) == size
                    && Extractor.shaOfFile(p) == sha
            }
            guard let found else { continue }      // stays pending; Restore reports it missing
            try? c.transaction { let st = try c.prepare("UPDATE trashed SET trash_path = ? WHERE file_id = ?;")
                                 st.bind(1, found).bind(2, id).done(); st.finalize() }
        }
    }

    static func forget(_ c: Catalog, _ id: Int) {
        try? c.transaction { let st = try c.prepare("DELETE FROM trashed WHERE file_id = ?;")
                             st.bind(1, id).done(); st.finalize() }
    }
}
