using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PhotoMerge;

/// Video facts. A re-encoded video shares no bytes with its original, so identity
/// rests on duration plus sampled frames (INHERITED §5, tier D).
public sealed record VideoFacts
{
    public double Duration { get; set; }
    /// dHash of three frames, at 10% / 50% / 90% of the duration.
    public List<ulong> Frames { get; set; } = new();
    /// 64x64 grayscale of the middle frame, for the same slope verification the
    /// still cascade uses.
    public byte[]? Thumb { get; set; }
    /// Local wall clock and its offset, when the recorder wrote them (Apple's
    /// `com.apple.quicktime.creationdate`, "2021-04-14T08:00:00+0800").
    public string? CapturedAt { get; set; }
    public string? UtcOffset { get; set; }
    /// The container's own creation date. QuickTime defines it as UTC, so it is an
    /// instant — never a wall clock (INHERITED §2.7).
    public double? UtcInstant { get; set; }
    public string? ContentID { get; set; }
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// What an ISO-BMFF / QuickTime container says about itself, read from its `moov`
/// box directly: no decoder is needed for any of it.
public static class Mp4
{
    public sealed class Info
    {
        public double Duration;
        public double? Created;                  // epoch seconds, from mvhd
        public int Width, Height;                // of the first video track, upright
        public Dictionary<string, string> Keys = new();   // mdta keys, e.g. com.apple.quicktime.creationdate
        public string? Location;                 // udta ©xyz, ISO 6709
    }

    private const int MaxMoov = 256 << 20;

    public static Info? Read(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hdr = new byte[16];
            long pos = 0, len = fs.Length;
            while (pos + 8 <= len)
            {
                fs.Position = pos;
                if (fs.Read(hdr, 0, 8) < 8) return null;
                long size = BinaryPrimitives.ReadUInt32BigEndian(hdr);
                var type = Encoding.Latin1.GetString(hdr, 4, 4);
                long head = 8;
                if (size == 1)
                {
                    if (fs.Read(hdr, 8, 8) < 8) return null;
                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8));
                    head = 16;
                }
                else if (size == 0) size = len - pos;
                if (size < head) return null;
                if (type == "moov")
                {
                    var n = size - head;
                    if (n <= 0 || n > MaxMoov || pos + size > len) return null;
                    var moov = new byte[n];
                    fs.ReadExactly(moov);
                    var info = new Info();
                    Moov(moov, info);
                    return info;
                }
                pos += size;
            }
        }
        catch { }
        return null;
    }

    private static IEnumerable<(string Type, int Start, int Length)> Boxes(byte[] b, int start, int end)
    {
        var p = start;
        while (p + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p));
            var type = Encoding.Latin1.GetString(b, p + 4, 4);
            var head = 8;
            if (size == 1)
            {
                if (p + 16 > end) yield break;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p + 8));
                head = 16;
            }
            else if (size == 0) size = end - p;
            if (size < head || p + size > end) yield break;
            yield return (type, p + head, (int)size - head);
            p += (int)size;
        }
    }

    private static uint U32(byte[] b, int p) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p));
    private static ulong U64(byte[] b, int p) => BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p));
    private static double Fixed(byte[] b, int p) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p)) / 65536.0;

    /// Seconds between 1904-01-01 (the QuickTime epoch) and 1970-01-01.
    private const long Epoch1904 = 2082844800;

    private static void Moov(byte[] b, Info info)
    {
        foreach (var (type, s, n) in Boxes(b, 0, b.Length))
        {
            if (type == "mvhd" && n >= 20)
            {
                ulong created, duration; uint scale;
                if (b[s] == 1 && n >= 32) { created = U64(b, s + 4); scale = U32(b, s + 20); duration = U64(b, s + 24); }
                else { created = U32(b, s + 4); scale = U32(b, s + 12); duration = U32(b, s + 16); }
                if (scale > 0 && duration != uint.MaxValue && duration != ulong.MaxValue) info.Duration = (double)duration / scale;
                // an unset date is 0, i.e. 1904; anything before 1970 is not a recording date
                if ((long)created > Epoch1904) info.Created = (long)created - Epoch1904;
            }
            else if (type == "trak") Trak(b, s, s + n, info);
            else if (type == "meta") Meta(b, s, s + n, info);
            else if (type == "udta")
            {
                foreach (var (ut, us, un) in Boxes(b, s, s + n))
                {
                    if (ut == "©xyz" && un > 4)
                    {
                        var tl = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(us));
                        if (tl > 0 && 4 + tl <= un) info.Location = Encoding.UTF8.GetString(b, us + 4, tl);
                    }
                    else if (ut == "meta") Meta(b, us, us + un, info);
                }
            }
        }
    }

    private static void Trak(byte[] b, int start, int end, Info info)
    {
        double w = 0, h = 0; double[]? m = null;
        var video = false;
        foreach (var (type, s, n) in Boxes(b, start, end))
        {
            if (type == "tkhd")
            {
                var o = s + (b[s] == 1 ? 36 : 24);     // past version/flags, dates, id, reserved, duration
                o += 8 + 8;                            // reserved, layer, group, volume, reserved
                if (o + 44 > s + n) continue;
                m = new[] { Fixed(b, o), Fixed(b, o + 4), Fixed(b, o + 12), Fixed(b, o + 16) };  // a b / c d
                w = Fixed(b, o + 36); h = Fixed(b, o + 40);
            }
            else if (type == "mdia")
            {
                foreach (var (mt, ms, mn) in Boxes(b, s, s + n))
                    if (mt == "hdlr" && mn >= 12 && Encoding.Latin1.GetString(b, ms + 8, 4) == "vide") video = true;
            }
        }
        if (!video || info.Width > 0 || m == null || w <= 0 || h <= 0) return;
        // the size as displayed: a phone held upright records a rotated landscape frame
        var dw = Math.Abs(m[0] * w + m[2] * h); var dh = Math.Abs(m[1] * w + m[3] * h);
        if (dw < 1 || dh < 1) { dw = w; dh = h; }
        info.Width = (int)Math.Round(dw); info.Height = (int)Math.Round(dh);
    }

    private static void Meta(byte[] b, int start, int end, Info info)
    {
        // ISO files make `meta` a full box (4 bytes of version and flags first); QuickTime does not.
        if (end - start >= 8 && Encoding.Latin1.GetString(b, start + 4, 4) != "hdlr"
            && Encoding.Latin1.GetString(b, start + 4, 4) != "keys") start += 4;
        var keys = new List<string>();
        foreach (var (type, s, n) in Boxes(b, start, end))
        {
            if (type == "keys" && n >= 8)
            {
                var count = (int)Math.Min(U32(b, s + 4), 4096);
                var p = s + 8;
                for (var i = 0; i < count && p + 8 <= s + n; i++)
                {
                    var size = (int)U32(b, p);
                    if (size < 8 || p + size > s + n) break;
                    keys.Add(Encoding.UTF8.GetString(b, p + 8, size - 8));
                    p += size;
                }
            }
            else if (type == "ilst")
            {
                foreach (var (_, es, en) in Boxes(b, s, s + n))
                {
                    var index = (int)U32(b, es - 4);          // the item's type is its 1-based key index
                    if (index < 1 || index > keys.Count) continue;
                    foreach (var (dt, ds, dn) in Boxes(b, es, es + en))
                    {
                        if (dt != "data" || dn < 8) continue;
                        var kind = U32(b, ds) & 0xFFFFFF;
                        if (kind == 1) info.Keys[keys[index - 1]] = Encoding.UTF8.GetString(b, ds + 8, dn - 8);
                    }
                }
            }
        }
    }
}

public static class VideoExtractor
{
    /// Sampling near the very start or end is unreliable — many containers have a
    /// black or partial first frame — so the positions are pulled inward.
    public static readonly double[] Positions = { 0.1, 0.5, 0.9 };

    /// The frame decoder: ffmpeg, shipped beside the app and run as a separate
    /// program. Null where it is absent — videos are then matched by content hash only.
    public static string? Ffmpeg => ffmpeg.Value;
    private static readonly Lazy<string?> ffmpeg = new(() => Platform.LocateTool("ffmpeg", "PM_FFMPEG"));

    public static VideoFacts? Extract(string path)
    {
        var info = Mp4.Read(path);
        if (info == null || !double.IsFinite(info.Duration) || info.Duration <= 0) return null;
        var dur = info.Duration;
        var v = new VideoFacts { Duration = dur, Width = info.Width, Height = info.Height };

        // Apple's local date, with its offset, is the best a video offers.
        if (info.Keys.TryGetValue("com.apple.quicktime.creationdate", out var cd) && LocalWithOffset(cd.Trim()) is var (local, off))
        {
            v.CapturedAt = local; v.UtcOffset = off;
        }
        if (info.Keys.TryGetValue("com.apple.quicktime.content.identifier", out var cid) && cid.Trim().Length > 0)
            v.ContentID = cid.Trim();
        // The container's creation date is UTC by specification: an instant. The Mac
        // reads AVFoundation's common creation-date item first and the movie header
        // after it; this port reads the movie header (`mvhd`) itself.
        // Clips from Android phones, action cameras and drones carry no such item: their
        // date is in the movie header alone, which `creationDate` reads. Without this
        // they were never dated and all went to Undated/ (audit R1). A header left at
        // zero reads as 1904, and one never set as 1970: neither is a date.
        if (v.UtcInstant == null && info.Created is { } created && created > 631_152_000)   // 1990
            v.UtcInstant = created;
        // ISO-6709 location string, e.g. "+37.7858-122.4064+010.000/"
        var loc = info.Keys.GetValueOrDefault("com.apple.quicktime.location.ISO6709") ?? info.Location;
        if (loc != null && ParseISO6709(loc.Trim()) is var (la, lo)) { v.Lat = la; v.Lon = lo; }

        for (var i = 0; i < Positions.Length; i++)
        {
            var t = Math.Max(0, Math.Min(dur - 0.05, dur * Positions[i]));
            var g = Frame256(path, t);
            if (g == null) continue;
            var (dh, thumb) = Grids.From256(g);
            v.Frames.Add(Grids.Dhash(dh));
            if (i == 1) v.Thumb = thumb;
        }
        // Without a decoder the container's own facts still stand: its date, place
        // and Live Photo identifier. Only frame matching is lost.
        return v;
    }

    /// One upright frame at `seconds`, stretched to 256x256 grayscale.
    public static byte[]? Frame256(string path, double seconds)
    {
        var raw = RunFfmpeg(path, seconds, new[] { "-vf", $"scale={Grids.Side}:{Grids.Side},format=gray", "-f", "rawvideo" });
        return raw != null && raw.Length == Grids.Side * Grids.Side ? raw : null;
    }

    /// One upright frame as a JPEG no larger than `maxSide`, for showing.
    public static byte[]? FrameJpeg(string path, double seconds, int maxSide)
    {
        var s = maxSide.ToString(CultureInfo.InvariantCulture);
        return RunFfmpeg(path, seconds, new[]
        {
            "-vf", $"scale='min({s},iw)':'min({s},ih)':force_original_aspect_ratio=decrease",
            "-q:v", "4", "-f", "image2", "-c:v", "mjpeg",
        });
    }

    private static byte[]? RunFfmpeg(string path, double seconds, string[] output)
    {
        var tool = Ffmpeg;
        if (tool == null) return null;
        try
        {
            var psi = new ProcessStartInfo(tool)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-v", "error", "-nostdin", "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", path,
                                      "-frames:v", "1", "-an", "-sn" }) psi.ArgumentList.Add(a);
            foreach (var a in output) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("-");
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync();
            using var ms = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            if (!copy.Wait(TimeSpan.FromSeconds(30)) || !p.WaitForExit(5000))
            {
                try { p.Kill(true); } catch { }
                return null;
            }
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch { return null; }
    }

    private static readonly Regex localRe = new(
        @"^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.\d+)?([+-])(\d{2}):?(\d{2})$", RegexOptions.CultureInvariant);

    /// "2021-04-14T08:00:00+0800" → ("2021:04:14 08:00:00", "+08:00").
    public static (string, string)? LocalWithOffset(string s)
    {
        var m = localRe.Match(s);
        if (!m.Success) return null;
        var g = m.Groups;
        return ($"{g[1].Value}:{g[2].Value}:{g[3].Value} {g[4].Value}:{g[5].Value}:{g[6].Value}", $"{g[7].Value}{g[8].Value}:{g[9].Value}");
    }

    public static (double, double)? ParseISO6709(string s)
    {
        // "+37.7858-122.4064+010.000/"  → signed decimal pairs
        var nums = new List<double>();
        var cur = "";
        foreach (var ch in s)
        {
            if (ch == '+' || ch == '-')
            {
                if (Fmt.ParseDouble(cur) is double d) nums.Add(d);
                cur = ch.ToString();
            }
            else if (char.IsDigit(ch) || ch == '.') cur += ch;
            else break;
        }
        if (Fmt.ParseDouble(cur) is double last) nums.Add(last);
        if (nums.Count < 2) return null;
        var (la, lo) = (nums[0], nums[1]);
        if (Math.Abs(la) < 0.0001 && Math.Abs(lo) < 0.0001) return null;   // null island
        return (la, lo);
    }

    /// Pack/unpack the frame hashes for the catalog.
    public static byte[] Pack(IReadOnlyList<ulong> hs)
    {
        var d = new byte[hs.Count * 8];
        for (var i = 0; i < hs.Count; i++) BinaryPrimitives.WriteUInt64BigEndian(d.AsSpan(i * 8), hs[i]);
        return d;
    }

    public static List<ulong> Unpack(byte[]? d)
    {
        var o = new List<ulong>();
        if (d == null || d.Length % 8 != 0) return o;
        for (var i = 0; i < d.Length; i += 8) o.Add(BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(i)));
        return o;
    }
}
