using System.Security.Cryptography;
using ImageMagick;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Exif.Makernotes;

namespace PhotoMerge;

/// Per-file facts. Everything the identity cascade and the resolver need.
public sealed record Facts
{
    public string Sha256 { get; set; } = "";
    /// SHA-256 of the 64x64 orientation-normalised luminance grid. Strong enough to
    /// mean "the same image content"; the 9x8 dHash grid was tried first and is far
    /// too coarse to support that claim — a 50% resize produces an identical one.
    public string? PixelHash { get; set; }
    public ulong? Dhash64 { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? CapturedAt { get; set; }     // "YYYY:MM:DD HH:MM:SS" as recorded
    public string? UtcOffset { get; set; }      // "+08:00" if the file says so
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    /// 64x64 grayscale, orientation-normalised. 16x16 was tried first and was far
    /// too coarse: nine pairs of genuinely different photographs all scored under
    /// the confirm threshold because detail averages away at that size.
    public byte[]? Thumb { get; set; }
    /// Exposure value, from ISO, shutter and aperture. Exposure settings are a light
    /// meter: a day of outdoor photography traces a brightness curve whose plateau
    /// straddles local solar noon, which is enough to estimate a timezone with no
    /// other photo located (PLAN §7.4).
    public double? Ev { get; set; }
    /// Video only.
    public double? Duration { get; set; }
    public byte[]? Frames { get; set; }
    /// An absolute instant, when the file records one (a video container).
    public double? UtcInstant { get; set; }
    /// Apple's assertion of which still and which movie make one Live Photo — the
    /// only reliable pairing (BUILDLOG §2.11). Filenames are not.
    public string? ContentID { get; set; }
    /// "embedded" for a Google Motion Photo: a JPEG carrying its clip inside.
    public string? Motion { get; set; }
    /// False when the container shows the file was cut short; null when it cannot say.
    public bool? Intact { get; set; }
}

/// Turning a decoded picture into the two grids every fingerprint is made from.
/// Shared by stills (ImageMagick) and video frames (ffmpeg): both hand over a
/// 256x256 grayscale stretch of the upright picture.
public static class Grids
{
    public const int Side = 256;

    /// Area-average a w×h grayscale buffer down to ow×oh, with fractional boxes.
    public static byte[] Shrink(byte[] g, int w, int h, int ow, int oh)
    {
        var o = new byte[ow * oh];
        double fx = (double)w / ow, fy = (double)h / oh;
        for (var y = 0; y < oh; y++)
        {
            double y0 = y * fy, y1 = (y + 1) * fy;
            for (var x = 0; x < ow; x++)
            {
                double x0 = x * fx, x1 = (x + 1) * fx;
                double sum = 0, area = 0;
                for (var sy = (int)y0; sy < h && sy < y1; sy++)
                {
                    var wy = Math.Min(sy + 1, y1) - Math.Max(sy, y0);
                    if (wy <= 0) continue;
                    for (var sx = (int)x0; sx < w && sx < x1; sx++)
                    {
                        var wx = Math.Min(sx + 1, x1) - Math.Max(sx, x0);
                        if (wx <= 0) continue;
                        sum += g[sy * w + sx] * wx * wy; area += wx * wy;
                    }
                }
                o[y * ow + x] = (byte)Math.Clamp(Math.Round(area > 0 ? sum / area : 0), 0, 255);
            }
        }
        return o;
    }

    /// The 9x8 grid for dHash and the 64x64 for verification, from one 256x256 decode.
    public static (byte[] Dh, byte[] Thumb) From256(byte[] g) =>
        (Shrink(g, Side, Side, 9, 8), Shrink(g, Side, Side, 64, 64));

    public static ulong Dhash(byte[] g)
    {
        ulong bits = 0;
        var i = 0;
        for (var row = 0; row < 8; row++)
            for (var col = 0; col < 8; col++)
            {
                if (g[row * 9 + col] < g[row * 9 + col + 1]) bits |= 1UL << i;
                i++;
            }
        return bits;
    }
}

public static class Extractor
{
    static Extractor()
    {
        // Files are read in parallel already; ImageMagick's own threads would fight them.
        try { ResourceLimits.Thread = 1; } catch { }
    }

    private static readonly byte[][] motionMarkers = new[]
    {
        "MotionPhoto=\"1\"", "MicroVideo=\"1\"", "MotionPhoto>1<", "MicroVideo>1<", "Semantic=\"MotionPhoto\"",
    }.Select(System.Text.Encoding.UTF8.GetBytes).ToArray();

    /// A Google Motion Photo announces its embedded clip in XMP near the start of
    /// the file (`GCamera:MicroVideo`, `GCamera:MotionPhoto`, or a Container
    /// directory with a MotionPhoto item). Reading 256 KB is enough and cheap.
    public static string? MotionMarker(byte[] data)
    {
        // A positive flag only: an edited export keeps `MotionPhoto="0"` after the
        // clip itself has been stripped.
        var head = data.AsSpan(0, Math.Min(data.Length, 256 * 1024));
        foreach (var marker in motionMarkers)
            if (head.IndexOf(marker) >= 0) return "embedded";
        return null;
    }

    /// The upright picture, stretched to 256x256 grayscale. Null if it cannot be decoded.
    public static byte[]? Gray256(string path)
    {
        try
        {
            var settings = new MagickReadSettings();
            // Let the JPEG decoder scale while decoding: a 48 MP photo costs little more than a small one.
            settings.SetDefine(MagickFormat.Jpeg, "size", "512x512");
            using var img = new MagickImage(path, settings);
            return Gray256(img);
        }
        catch { return null; }
    }

    public static byte[]? Gray256(MagickImage img)
    {
        try
        {
            img.AutoOrient();
            if (img.HasAlpha) { img.ColorAlpha(MagickColors.Black); }
            img.FilterType = FilterType.Box;
            img.Resize(new MagickGeometry(Grids.Side, Grids.Side) { IgnoreAspectRatio = true });
            img.ColorSpace = ColorSpace.Gray;
            img.Depth = 8;
            var bytes = img.ToByteArray(MagickFormat.Gray);
            return bytes.Length == Grids.Side * Grids.Side ? bytes : null;
        }
        catch { return null; }
    }

    /// The content hash the catalog stores, for any bytes.
    public static string Sha(byte[] data) => Fmt.Hex(SHA256.HashData(data));

    /// The same hash, streamed from disk in 4 MB pieces: a 4 GB video must not be
    /// read whole into memory to be checked (review finding 8). Null if unreadable.
    public static string? ShaOfFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4 << 20, FileOptions.SequentialScan);
            using var h = SHA256.Create();
            return Fmt.Hex(h.ComputeHash(fs));
        }
        catch { return null; }
    }

    private static byte[]? Head(string path, int n)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[(int)Math.Min(n, fs.Length)];
            var got = 0;
            while (got < buf.Length) { var r = fs.Read(buf, got, buf.Length - got); if (r <= 0) break; got += r; }
            return got == buf.Length ? buf : buf[..got];
        }
        catch { return null; }
    }

    private static string? Clean(string? s)
    {
        if (s == null) return null;
        s = s.Trim('\0', ' ', '\t', '\r', '\n');
        return s.Length == 0 ? null : s;
    }

    private static double? Deg(MetadataExtractor.Directory gps, int tag)
    {
        var r = gps.GetRationalArray(tag);
        if (r == null || r.Length == 0) return null;
        double v = 0, div = 1;
        foreach (var part in r.Take(3))
        {
            if (part.Denominator == 0) return null;
            v += part.ToDouble() / div; div *= 60;
        }
        return v;
    }

    /// GPS in EXIF is degrees + a hemisphere ref; sign it here so the rest of the
    /// app never has to think about it.
    private static (double, double)? Coord(MetadataExtractor.Directory gps)
    {
        var la = Deg(gps, GpsDirectory.TagLatitude);
        var lo = Deg(gps, GpsDirectory.TagLongitude);
        if (la == null || lo == null) return null;
        var laRef = Clean(gps.GetString(GpsDirectory.TagLatitudeRef)) ?? "N";
        var loRef = Clean(gps.GetString(GpsDirectory.TagLongitudeRef)) ?? "E";
        var lat = laRef.StartsWith("S", StringComparison.OrdinalIgnoreCase) ? -la.Value : la.Value;
        var lon = loRef.StartsWith("W", StringComparison.OrdinalIgnoreCase) ? -lo.Value : lo.Value;
        if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return null;
        // INHERITED: reject the null island — a 0,0 fix is a missing fix
        if (Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001) return null;
        return (lat, lon);
    }

    // EXIF tags read by number, so a library rename cannot silently lose one.
    private const int TagMake = 0x010F, TagModel = 0x0110;
    private const int TagDateTimeOriginal = 0x9003, TagDateTimeDigitized = 0x9004;
    private const int TagOffsetTime = 0x9010, TagOffsetTimeOriginal = 0x9011;
    private const int TagExposureTime = 0x829A, TagFNumber = 0x829D, TagISO = 0x8827;
    private const int TagImageWidth = 0x0100, TagImageHeight = 0x0101;
    private const int TagExifImageWidth = 0xA002, TagExifImageHeight = 0xA003;
    private const int TagAppleContentIdentifier = 0x0011;

    public static Facts? Extract(string path, bool isImage)
    {
        var sha = ShaOfFile(path);
        if (sha == null) return null;
        var f = new Facts { Sha256 = sha };

        if (!isImage)
        {
            // Video: duration + sampled frames (tier D). Hashed in pieces: on a
            // removable or network volume reading the whole file into memory, with ten
            // workers doing it at once, is too much (audit C3).
            f.Intact = Integrity.Check(path);
            var v = VideoExtractor.Extract(path);
            if (v != null)
            {
                f.Duration = v.Duration;
                f.Frames = v.Frames.Count > 0 ? VideoExtractor.Pack(v.Frames) : null;
                f.Thumb = v.Thumb;
                f.CapturedAt = v.CapturedAt;
                f.UtcOffset = v.UtcOffset;
                f.UtcInstant = v.UtcInstant;
                f.ContentID = v.ContentID;
                f.Lat = v.Lat; f.Lon = v.Lon;
                f.Width = v.Width; f.Height = v.Height;
                f.Dhash64 = v.Frames.Count > 0 ? v.Frames[0] : null;
            }
            return f;
        }

        // The Mac checks the bytes it already holds; this port streams the file, so it
        // asks the same question of the path.
        f.Intact = Integrity.Check(path);
        var head = Head(path, 256 * 1024);
        if (head != null) f.Motion = MotionMarker(head);

        IReadOnlyList<MetadataExtractor.Directory>? dirs = null;
        try { dirs = ImageMetadataReader.ReadMetadata(path); } catch { }
        if (dirs != null)
        {
            var ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
            var exifs = dirs.OfType<ExifSubIfdDirectory>().ToList();
            if (ifd0 != null)
            {
                f.Make = Clean(ifd0.GetString(TagMake));
                f.Model = Clean(ifd0.GetString(TagModel));
            }
            var apple = dirs.OfType<AppleMakernoteDirectory>().FirstOrDefault();
            var cid = Clean(apple?.GetString(TagAppleContentIdentifier));
            if (cid != null) f.ContentID = cid;

            string? Str(int tag) => exifs.Select(e => Clean(e.GetString(tag))).FirstOrDefault(s => s != null);
            f.CapturedAt = Str(TagDateTimeOriginal) ?? Str(TagDateTimeDigitized);
            f.UtcOffset = Str(TagOffsetTimeOriginal) ?? Str(TagOffsetTime);

            var gps = dirs.OfType<GpsDirectory>().FirstOrDefault();
            if (gps != null && Coord(gps) is var (lat, lon)) { f.Lat = lat; f.Lon = lon; }

            // EV = log2(N^2 / t) - log2(ISO/100)
            foreach (var e in exifs)
            {
                if (e.TryGetDouble(TagExposureTime, out var t) && e.TryGetDouble(TagFNumber, out var n)
                    && e.TryGetInt32(TagISO, out var iso) && t > 0 && n > 0 && iso > 0)
                {
                    f.Ev = Math.Log2(n * n / t) - Math.Log2(iso / 100.0);
                    break;
                }
            }
        }

        // The size as stored, before any rotation. A header read, not a decode.
        try
        {
            var info = new MagickImageInfo(path);
            f.Width = (int)info.Width; f.Height = (int)info.Height;
        }
        catch
        {
            if (dirs != null)
            {
                foreach (var d in dirs)
                {
                    foreach (var (wt, ht) in new[] { (TagExifImageWidth, TagExifImageHeight), (TagImageWidth, TagImageHeight) })
                    {
                        if (f.Width > 0) break;
                        if ((d is ExifSubIfdDirectory || d is ExifIfd0Directory)
                            && d.TryGetInt32(wt, out var w) && d.TryGetInt32(ht, out var h) && w > 0 && h > 0)
                        { f.Width = w; f.Height = h; }
                    }
                }
            }
        }

        var g = Gray256(path);
        if (g != null)
        {
            var (dh, thumb) = Grids.From256(g);
            f.Dhash64 = Grids.Dhash(dh);
            f.PixelHash = Sha(thumb)[..32];
            f.Thumb = thumb;
        }
        return f;
    }
}
