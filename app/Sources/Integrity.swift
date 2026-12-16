import Foundation

/// Is the file all there? A copy cut short by a failed transfer still opens, still
/// shows a picture (grey below the cut) and can still have "the most pixels" — the
/// keeper rule chose a 97 % file over its whole re-save (audit D5). The decoder does
/// not say; the container does:
///
///   JPEG   the image ends with an end-of-image marker
///   PNG    the chunks run through to IEND
///   HEIC, MOV, MP4   every top-level box fits inside the file
///
/// `false` is a claim — the file is provably incomplete. Anything this cannot judge
/// (TIFF, RAW, GIF, WebP, a format it does not know) is `nil`, never `false`: an
/// unknown file is not ranked below a known one.
enum Integrity {

    /// Bytes at an offset; fewer than asked at the end of the file.
    typealias Reader = (_ offset: Int, _ count: Int) -> Data

    static func check(_ path: String) -> Bool? {
        guard let fh = FileHandle(forReadingAtPath: path) else { return nil }
        defer { try? fh.close() }
        guard let size = try? fh.seekToEnd() else { return nil }
        return check(size: Int(size)) { off, n in
            guard (try? fh.seek(toOffset: UInt64(off))) != nil else { return Data() }
            return (try? fh.read(upToCount: n)) ?? Data()
        }
    }

    static func check(_ data: Data) -> Bool? {
        check(size: data.count) { off, n in
            guard off < data.count else { return Data() }
            let s = data.startIndex + off
            return data.subdata(in: s..<min(data.endIndex, s + n))
        }
    }

    static func check(size: Int, _ read: Reader) -> Bool? {
        let head = [UInt8](read(0, 12))
        guard head.count >= 12 else { return nil }
        if head[0] == 0xFF, head[1] == 0xD8 { return jpeg(size, read) }
        if head.starts(with: [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) { return png(size, read) }
        if head[4...7].elementsEqual([0x66, 0x74, 0x79, 0x70]) { return boxes(size, read) }     // "ftyp"
        return nil
    }

    // MARK: JPEG

    /// Nearly every whole JPEG ends with FF D9, perhaps followed by zero padding:
    /// that is settled from the last few kilobytes. One that does not — a motion
    /// photo with a clip appended, a maker's trailer — is walked marker by marker.
    private static func jpeg(_ size: Int, _ read: Reader) -> Bool {
        let tail = [UInt8](read(max(0, size - 4096), 4096))
        var end = tail.count
        while end > 0, tail[end - 1] == 0 { end -= 1 }
        if end >= 2, tail[end - 2] == 0xFF, tail[end - 1] == 0xD9 { return true }

        // Segments up to the first scan: each is FF, a marker, a two-byte length.
        var pos = 2
        while pos + 4 <= size {
            let h = [UInt8](read(pos, 4))
            guard h.count == 4, h[0] == 0xFF else { return false }
            if h[1] == 0xFF { pos += 1; continue }                       // fill byte
            if h[1] == 0xD9 { return true }
            if h[1] == 0xDA { break }                                    // start of scan
            if h[1] == 0x01 || (0xD0...0xD8).contains(h[1]) { pos += 2; continue }
            pos += 2 + (Int(h[2]) << 8 | Int(h[3]))
        }
        guard pos + 4 <= size else { return false }
        // In scan data FF is followed by 00 (a literal FF) or a restart marker; any
        // other marker ends the scan: D9 ends the image, the rest have a length.
        var inScan = false
        while pos < size {
            if !inScan {
                let h = [UInt8](read(pos, 4))
                guard h.count == 4, h[0] == 0xFF else { return false }
                if h[1] == 0xFF { pos += 1; continue }
                if h[1] == 0xD9 { return true }
                let len = Int(h[2]) << 8 | Int(h[3])
                pos += 2 + len
                if h[1] == 0xDA { inScan = true }
                continue
            }
            let chunk = [UInt8](read(pos, 1 << 20))
            guard chunk.count >= 2 else { return false }
            var i = 0, found = -1
            while i + 1 < chunk.count {
                if chunk[i] == 0xFF {
                    let m = chunk[i + 1]
                    if m == 0x00 || (0xD0...0xD7).contains(m) { i += 2; continue }
                    if m == 0xFF { i += 1; continue }
                    found = i; break
                }
                i += 1
            }
            if found >= 0 { pos += found; inScan = false }
            else { pos += chunk.count - 1 }                               // keep a trailing FF in view
        }
        return false
    }

    // MARK: PNG

    private static func png(_ size: Int, _ read: Reader) -> Bool {
        // the usual case: the file ends with the IEND chunk
        let tail = [UInt8](read(max(0, size - 12), 12))
        if tail.count == 12, tail[4...7].elementsEqual([0x49, 0x45, 0x4E, 0x44]) { return true }
        var pos = 8
        while pos + 12 <= size {
            let h = [UInt8](read(pos, 8))
            guard h.count == 8 else { return false }
            let len = Int(h[0]) << 24 | Int(h[1]) << 16 | Int(h[2]) << 8 | Int(h[3])
            if h[4...7].elementsEqual([0x49, 0x45, 0x4E, 0x44]) { return pos + 12 <= size }
            pos += 12 + len
        }
        return false
    }

    // MARK: ISO base media (HEIC, AVIF, MOV, MP4)

    private static func boxes(_ size: Int, _ read: Reader) -> Bool? {
        var pos = 0, sawData = false
        while pos < size {
            let h = [UInt8](read(pos, 16))
            // a few stray bytes after the last box are padding, not a missing part
            guard h.count >= 8 else { return sawData ? true : false }
            var len = Int(h[0]) << 24 | Int(h[1]) << 16 | Int(h[2]) << 8 | Int(h[3])
            let type = String(decoding: h[4...7], as: UTF8.self)
            if len == 0 { return sawData ? true : nil }                   // "to the end of the file": cannot say
            if len == 1 {
                guard h.count == 16 else { return false }
                len = h[8...15].reduce(0) { $0 << 8 | Int($1) }
            }
            guard len >= 8 else { return nil }                            // not a box: trailing data we do not know
            if len > size - pos { return false }                          // a box that runs past the end
            if type == "mdat" || type == "moov" || type == "meta" { sawData = true }
            pos += len
        }
        return sawData ? true : nil
    }
}
