using System.Text;

namespace PhotoMerge;

/// INHERITED §2.2 — the extension lies. Type comes from magic bytes, and ISO-BMFF
/// `ftyp` brands are what separate HEIC from MP4: both are BMFF containers, so
/// container detection alone is not enough.
public static class Sniff
{
    public enum Kind { Image, Video }

    /// The Swift raw value: "image" / "video" (stored in SQL).
    public static string RawValue(this Kind k) => k == Kind.Image ? "image" : "video";

    public static Kind? KindFrom(string? s) => s switch
    {
        "image" => Kind.Image,
        "video" => Kind.Video,
        _ => null,
    };

    public sealed record Result
    {
        public Kind Kind { get; init; }
        public string Mime { get; init; } = "";
    }

    /// Brands that mean "still image" even though the container is the same as video.
    private static readonly HashSet<string> imageBrands = new(StringComparer.Ordinal)
    {
        "heic", "heix", "heim", "heis", "hevc", "hevx",   // HEIF image
        "mif1", "msf1", "miaf",                            // generic HEIF
        "avif", "avis",                                    // AVIF
    };
    private static readonly HashSet<string> videoBrands = new(StringComparer.Ordinal)
    {
        "qt  ", "isom", "iso2", "mp41", "mp42", "mp4v", "M4V ", "M4A ",
        "avc1", "dash", "3gp4", "3gp5", "hevd",
    };

    private static bool Starts(byte[] b, params byte[] with)
    {
        if (b.Length < with.Length) return false;
        for (var i = 0; i < with.Length; i++) if (b[i] != with[i]) return false;
        return true;
    }

    private static bool Is(byte[] b, int at, string ascii)
    {
        if (b.Length < at + ascii.Length) return false;
        for (var i = 0; i < ascii.Length; i++) if (b[at + i] != (byte)ascii[i]) return false;
        return true;
    }

    /// The same under the name `Imaging.cs` calls it by.
    public static Result? SniffFile(string url) => SniffValue(url);

    /// Swift's `Sniff.sniff(_:)` — a member may not carry its type's name in C#.
    public static Result? SniffValue(string url)
    {
        byte[] b;
        try
        {
            using var fh = new FileStream(url, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[32];
            var n = fh.ReadAtLeast(head, 32, throwOnEndOfStream: false);
            if (n < 12) return null;
            b = head[..n];
        }
        catch { return null; }

        // JPEG
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return new Result { Kind = Kind.Image, Mime = "image/jpeg" };
        // PNG
        if (Starts(b, 0x89, 0x50, 0x4E, 0x47)) return new Result { Kind = Kind.Image, Mime = "image/png" };
        // GIF
        if (Is(b, 0, "GIF8")) return new Result { Kind = Kind.Image, Mime = "image/gif" };
        // TIFF (and most RAW)
        if (Starts(b, 0x49, 0x49, 0x2A, 0x00) || Starts(b, 0x4D, 0x4D, 0x00, 0x2A))
            return new Result { Kind = Kind.Image, Mime = "image/tiff" };
        // WebP:  RIFF ???? WEBP
        if (Is(b, 0, "RIFF") && b.Length >= 12 && Is(b, 8, "WEBP"))
            return new Result { Kind = Kind.Image, Mime = "image/webp" };
        // ISO-BMFF: ....ftypBRND
        if (b.Length >= 12 && Is(b, 4, "ftyp"))
        {
            // `String(bytes:encoding: .ascii) ?? ""`: not ASCII, no brand
            var brand = "";
            if (b[8] < 0x80 && b[9] < 0x80 && b[10] < 0x80 && b[11] < 0x80) brand = Encoding.ASCII.GetString(b, 8, 4);
            if (imageBrands.Contains(brand)) return new Result { Kind = Kind.Image, Mime = "image/heic" };
            if (videoBrands.Contains(brand)) return new Result { Kind = Kind.Video, Mime = "video/mp4" };
            // unknown brand in a BMFF container: treat as video, the safer default —
            // an unplayable image is recoverable, a silently-skipped video is not
            return new Result { Kind = Kind.Video, Mime = "video/mp4" };
        }
        return null;
    }
}
