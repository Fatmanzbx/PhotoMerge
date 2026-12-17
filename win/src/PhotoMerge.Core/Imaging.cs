using ImageMagick;

namespace PhotoMerge;

/// Pictures for showing, as opposed to fingerprinting: any photo or video the app
/// reads, as a small upright JPEG the window can display.
public static class Imaging
{
    /// Null if the file cannot be decoded.
    public static byte[]? PreviewJpeg(string path, int maxSide)
    {
        var kind = Sniff.SniffFile(path);
        if (kind?.Kind == Sniff.Kind.Video)
        {
            var info = Mp4.Read(path);
            var t = info != null && info.Duration > 0 ? Math.Min(info.Duration * 0.5, Math.Max(0, info.Duration - 0.05)) : 0;
            return VideoExtractor.FrameJpeg(path, t, maxSide);
        }
        try
        {
            var settings = new MagickReadSettings();
            settings.SetDefine(MagickFormat.Jpeg, "size", $"{maxSide * 2}x{maxSide * 2}");
            using var img = new MagickImage(path, settings);
            img.AutoOrient();
            if (img.Width > maxSide || img.Height > maxSide) img.Thumbnail((uint)maxSide, (uint)maxSide);
            img.Strip();
            img.ColorSpace = ColorSpace.sRGB;
            if (img.HasAlpha) img.ColorAlpha(MagickColors.White);
            img.Quality = 85;
            return img.ToByteArray(MagickFormat.Jpeg);
        }
        catch { return null; }
    }
}
