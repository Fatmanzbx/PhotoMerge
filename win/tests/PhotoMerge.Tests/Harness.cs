using System.Collections;
using ImageMagick;

namespace PhotoMerge.Tests;

// Headless test harness. Exercises the engine's pure parts against real files and
// against hand-built cases from INHERITED.md. No UI, no actors.
public static partial class T
{
    public static int Failures, Checks;

    public static void Check(string name, bool cond, string detail = "")
    {
        Checks += 1;
        if (cond) Console.WriteLine($"  ok    {name}");
        else { Failures += 1; Console.WriteLine($"  FAIL  {name}  {detail}"); }
    }

    /// Swift's `eq`. Collections compare by value, as Swift's do: sequences in
    /// order, sets and dictionaries regardless of it.
    public static void Eq<TValue>(string name, TValue got, TValue want)
    {
        Check(name, Same(got, want), $"got {Show(got)}, want {Show(want)}");
    }

    /// Two sets (or any two collections, compared as sets).
    public static void EqSet<TValue>(string name, IEnumerable<TValue>? got, IEnumerable<TValue>? want)
    {
        var ok = got == null || want == null
            ? got == null && want == null
            : new HashSet<TValue>(got).SetEquals(want);
        Check(name, ok, $"got {Show(got)}, want {Show(want)}");
    }

    /// Two sequences, element by element, in order.
    public static void EqSeq<TValue>(string name, IEnumerable<TValue>? got, IEnumerable<TValue>? want)
    {
        var ok = got == null || want == null
            ? got == null && want == null
            : got.Count() == want.Count() && got.Zip(want).All(p => Same(p.First, p.Second));
        Check(name, ok, $"got {Show(got)}, want {Show(want)}");
    }

    /// Two dictionaries: same keys, same values.
    public static void EqDict<TKey, TValue>(string name, IReadOnlyDictionary<TKey, TValue>? got,
                                            IReadOnlyDictionary<TKey, TValue>? want)
    {
        Check(name, Same(got, want), $"got {Show(got)}, want {Show(want)}");
    }

    /// Structural equality, as Swift's `==` on values.
    public static bool Same(object? a, object? b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (a is string || b is string) return a.Equals(b);
        if (a is IDictionary da && b is IDictionary db)
        {
            if (da.Count != db.Count) return false;
            foreach (DictionaryEntry e in da)
                if (!db.Contains(e.Key) || !Same(e.Value, db[e.Key])) return false;
            return true;
        }
        if (a is IEnumerable ea && b is IEnumerable eb)
        {
            var la = ea.Cast<object?>().ToList();
            var lb = eb.Cast<object?>().ToList();
            if (la.Count != lb.Count) return false;
            if (IsSet(a) || IsSet(b))
                return la.All(x => lb.Any(y => Same(x, y)));
            for (var i = 0; i < la.Count; i++) if (!Same(la[i], lb[i])) return false;
            return true;
        }
        return a.Equals(b);
    }

    private static bool IsSet(object o) =>
        o.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ISet<>));

    public static string Show(object? v)
    {
        switch (v)
        {
            case null: return "nil";
            case string s: return s;
            case double d: return Fmt.Swift(d);
            case IDictionary dict:
                var parts = new List<string>();
                foreach (DictionaryEntry e in dict) parts.Add($"{Show(e.Key)}: {Show(e.Value)}");
                return "[" + string.Join(", ", parts) + "]";
            case IEnumerable e:
                var items = e.Cast<object?>().ToList();
                var shown = items.Take(24).Select(Show).ToList();
                if (items.Count > 24) shown.Add($"… {items.Count} in all");
                return "[" + string.Join(", ", shown) + "]";
            default: return v.ToString() ?? "";
        }
    }

    // ---------------------------------------------------------------- files

    /// A fresh, empty directory under the system's temporary directory.
    public static string TempDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid()}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// `try? FileManager.default.removeItem(at:)` for a directory.
    public static void RemoveDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    /// `try? FileManager.default.removeItem(at:)` for a file.
    public static void RemoveFile(string path)
    {
        try { File.Delete(path); } catch { }
    }

    /// `try? Data(text.utf8).write(to:)`.
    public static void WriteText(string path, string text)
    {
        try { File.WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(text)); } catch { }
    }

    /// `try? Catalog(url:)`.
    public static Catalog? OpenCatalog(string path)
    {
        try { return new Catalog(path); } catch { return null; }
    }

    // ---------------------------------------------------------------- cascade

    /// A synthetic 64x64 thumb filled with one value. MAE between two of them is
    /// exactly the difference of those values, at every resolution — i.e. zero slope.
    public static byte[] Flat(byte v)
    {
        var a = new byte[64 * 64];
        Array.Fill(a, v);
        return a;
    }

    /// 64x64 with fine detail that survives at full size but averages away when shrunk
    /// to 16x16 — the signature of two genuinely different photographs.
    public static byte[] Detailed(int seed)
    {
        var @out = new byte[64 * 64];
        Array.Fill(@out, (byte)128);
        var x = unchecked((ulong)((long)seed * 2654435761L + 1));
        for (var i = 0; i < @out.Length; i++)
        {
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;          // xorshift, deterministic
            // high-frequency swing around a constant mean, so the 16x16 average matches
            @out[i] = unchecked((byte)(128 + ((int)(x % 121) - 60)));
        }
        return @out;
    }

    /// Swift's `thumb: nil`. C# cannot tell an omitted argument from an explicit
    /// null, and the Swift default is `flat(128)` / `flat(120)`, not nil.
    public static readonly byte[] NoThumb = new byte[0];

    public static Clusterer.Item Item(int id, string? sha = null, string? pixel = null, ulong? dhash = null,
                                      int bytes = 1000, int w = 100, int h = 100, byte[]? thumb = null,
                                      string? capturedAt = null)
    {
        return new Clusterer.Item
        {
            Id = id, Sha = sha, Pixel = pixel, Dhash = dhash, Bytes = bytes,
            Width = w, Height = h,
            Thumb = ReferenceEquals(thumb, NoThumb) ? null : thumb ?? Flat(128),
            CapturedAt = capturedAt,
        };
    }

    // ---------------------------------------------------------------- video, tier D

    public static Clusterer.Video Vid(int id, double dur, IEnumerable<ulong> frames, int bytes = 1000,
                                      int pixels = 1920 * 1080, byte[]? thumb = null,
                                      string? at = null)
    {
        return new Clusterer.Video
        {
            Id = id, Duration = dur, Frames = frames.ToList(), Bytes = bytes, Pixels = pixels,
            Thumb = ReferenceEquals(thumb, NoThumb) ? null : thumb ?? Flat(120),
            CapturedAt = at,
        };
    }

    // ---------------------------------------------------------------- resolver

    public static Resolver.Claim Claim(string? t, string? off = null, double? lat = null, double? lon = null,
                                       double mtime = 0)
    {
        return new Resolver.Claim { CapturedAt = t, UtcOffset = off, Lat = lat, Lon = lon, Mtime = mtime };
    }

    public static Resolver.Input Input(int id, params Resolver.Claim[] cs)
    {
        return new Resolver.Input { ClusterID = id, Claims = cs.ToList() };
    }

    // ---------------------------------------------------------------- pictures

    /// A small, distinct JPEG — real bytes for the real extractor.
    ///
    /// The Swift harness paints twelve random rectangles with CoreGraphics and
    /// encodes with ImageIO; this paints the same rectangles from the same
    /// generator into a plain RGB buffer and encodes with Magick.NET. The same
    /// seed always gives the same bytes; different seeds give different pictures.
    public static void WriteJPEG(string path, int seed, int side = 96, string? exifDate = null)
    {
        var px = new byte[side * side * 3];                  // black, as an untouched CGContext encodes
        var x = unchecked((ulong)((long)seed * 2654435761L + 7));
        double R() { x ^= x << 13; x ^= x >> 7; x ^= x << 17; return (double)(x % 1000) / 1000; }
        for (var n = 0; n < 12; n++)
        {
            byte red = (byte)Math.Round(R() * 255), green = (byte)Math.Round(R() * 255), blue = (byte)Math.Round(R() * 255);
            double rx = R() * side, ry = R() * side, rw = R() * side, rh = R() * side;
            int x0 = Math.Clamp((int)Math.Round(rx), 0, side), x1 = Math.Clamp((int)Math.Round(rx + rw), 0, side);
            // CoreGraphics counts y from the bottom edge
            int y0 = Math.Clamp(side - (int)Math.Round(ry + rh), 0, side), y1 = Math.Clamp(side - (int)Math.Round(ry), 0, side);
            for (var yy = y0; yy < y1; yy++)
            {
                for (var xx = x0; xx < x1; xx++)
                {
                    var i = (yy * side + xx) * 3;
                    px[i] = red; px[i + 1] = green; px[i + 2] = blue;
                }
            }
        }
        try
        {
            using var img = new MagickImage();
            img.ReadPixels(px, new PixelReadSettings((uint)side, (uint)side, StorageType.Char, PixelMapping.RGB));
            img.Format = MagickFormat.Jpeg;
            img.Quality = 92;
            if (exifDate != null)
            {
                var exif = new ExifProfile();
                exif.SetValue(ExifTag.DateTimeOriginal, exifDate);
                img.SetProfile(exif);
            }
            img.Write(path);
        }
        catch { }
    }
}
