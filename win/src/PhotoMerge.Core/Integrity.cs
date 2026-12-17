using System.Text;

namespace PhotoMerge;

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
/// (TIFF, RAW, GIF, WebP, a format it does not know) is `null`, never `false`: an
/// unknown file is not ranked below a known one.
public static class Integrity
{
    /// Bytes at an offset; fewer than asked at the end of the file.
    /// (Swift's `typealias Reader = (_ offset: Int, _ count: Int) -> Data`; the offset
    /// is a byte position, so `long`: a video can be larger than 2 GB.)
    public delegate byte[] Reader(long offset, int count);

    public static bool? Check(string path)
    {
        FileStream fh;
        try { fh = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch { return null; }
        using (fh)
        {
            long size;
            try { size = fh.Length; } catch { return null; }
            return Check(size: size, (off, n) =>
            {
                try
                {
                    fh.Seek(off, SeekOrigin.Begin);
                    var buf = new byte[n];
                    var got = 0;
                    while (got < n)
                    {
                        var k = fh.Read(buf, got, n - got);
                        if (k <= 0) break;
                        got += k;
                    }
                    return got == n ? buf : buf[..got];
                }
                catch { return Array.Empty<byte>(); }
            });
        }
    }

    public static bool? Check(byte[] data) =>
        Check(size: data.LongLength, (off, n) =>
        {
            if (off >= data.LongLength) return Array.Empty<byte>();
            var s = (int)off;
            return data[s..(int)Math.Min(data.LongLength, (long)s + n)];
        });

    public static bool? Check(long size, Reader read)
    {
        var head = read(0, 12);
        if (head.Length < 12) return null;
        if (head[0] == 0xFF && head[1] == 0xD8) return Jpeg(size, read);
        if (head.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return Png(size, read);
        if (head.AsSpan(4, 4).SequenceEqual(new byte[] { 0x66, 0x74, 0x79, 0x70 })) return Boxes(size, read);     // "ftyp"
        return null;
    }

    // MARK: JPEG

    /// Nearly every whole JPEG ends with FF D9, perhaps followed by zero padding:
    /// that is settled from the last few kilobytes. One that does not — a motion
    /// photo with a clip appended, a maker's trailer — is walked marker by marker.
    private static bool Jpeg(long size, Reader read)
    {
        var tail = read(Math.Max(0, size - 4096), 4096);
        var end = tail.Length;
        while (end > 0 && tail[end - 1] == 0) end -= 1;
        if (end >= 2 && tail[end - 2] == 0xFF && tail[end - 1] == 0xD9) return true;

        // Segments up to the first scan: each is FF, a marker, a two-byte length.
        long pos = 2;
        while (pos + 4 <= size)
        {
            var h = read(pos, 4);
            if (!(h.Length == 4 && h[0] == 0xFF)) return false;
            if (h[1] == 0xFF) { pos += 1; continue; }                       // fill byte
            if (h[1] == 0xD9) return true;
            if (h[1] == 0xDA) break;                                        // start of scan
            if (h[1] == 0x01 || (h[1] >= 0xD0 && h[1] <= 0xD8)) { pos += 2; continue; }
            pos += 2 + (h[2] << 8 | h[3]);
        }
        if (!(pos + 4 <= size)) return false;
        // In scan data FF is followed by 00 (a literal FF) or a restart marker; any
        // other marker ends the scan: D9 ends the image, the rest have a length.
        var inScan = false;
        while (pos < size)
        {
            if (!inScan)
            {
                var h = read(pos, 4);
                if (!(h.Length == 4 && h[0] == 0xFF)) return false;
                if (h[1] == 0xFF) { pos += 1; continue; }
                if (h[1] == 0xD9) return true;
                var len = h[2] << 8 | h[3];
                pos += 2 + len;
                if (h[1] == 0xDA) inScan = true;
                continue;
            }
            var chunk = read(pos, 1 << 20);
            if (chunk.Length < 2) return false;
            int i = 0, found = -1;
            while (i + 1 < chunk.Length)
            {
                if (chunk[i] == 0xFF)
                {
                    var m = chunk[i + 1];
                    if (m == 0x00 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
                    if (m == 0xFF) { i += 1; continue; }
                    found = i; break;
                }
                i += 1;
            }
            if (found >= 0) { pos += found; inScan = false; }
            else pos += chunk.Length - 1;                                   // keep a trailing FF in view
        }
        return false;
    }

    // MARK: PNG

    private static readonly byte[] iend = { 0x49, 0x45, 0x4E, 0x44 };

    private static bool Png(long size, Reader read)
    {
        // the usual case: the file ends with the IEND chunk
        var tail = read(Math.Max(0, size - 12), 12);
        if (tail.Length == 12 && tail.AsSpan(4, 4).SequenceEqual(iend)) return true;
        long pos = 8;
        while (pos + 12 <= size)
        {
            var h = read(pos, 8);
            if (h.Length != 8) return false;
            var len = (long)h[0] << 24 | (long)h[1] << 16 | (long)h[2] << 8 | h[3];
            if (h.AsSpan(4, 4).SequenceEqual(iend)) return pos + 12 <= size;
            pos += 12 + len;
        }
        return false;
    }

    // MARK: ISO base media (HEIC, AVIF, MOV, MP4)

    private static bool? Boxes(long size, Reader read)
    {
        long pos = 0;
        var sawData = false;
        while (pos < size)
        {
            var h = read(pos, 16);
            // a few stray bytes after the last box are padding, not a missing part
            if (h.Length < 8) return sawData ? true : false;
            var len = (long)h[0] << 24 | (long)h[1] << 16 | (long)h[2] << 8 | h[3];
            var type = Encoding.UTF8.GetString(h, 4, 4);
            if (len == 0) return sawData ? true : null;                    // "to the end of the file": cannot say
            if (len == 1)
            {
                if (h.Length != 16) return false;
                len = 0;
                unchecked { for (var k = 8; k < 16; k++) len = len << 8 | h[k]; }
            }
            if (len < 8) return null;                                       // not a box: trailing data we do not know
            if (len > size - pos) return false;                             // a box that runs past the end
            if (type == "mdat" || type == "moov" || type == "meta") sawData = true;
            pos += len;
        }
        return sawData ? true : null;
    }
}
