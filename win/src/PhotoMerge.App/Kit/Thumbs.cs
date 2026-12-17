using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PhotoMerge.App;

/// Small pictures of files, decoded off the UI thread and kept for a while.
public static class Thumbs
{
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> cache = new();
    private static readonly ConcurrentQueue<string> order = new();
    private static readonly SemaphoreSlim gate = new(Math.Max(2, Environment.ProcessorCount / 2));
    private const int Keep = 1500;

    /// The picture, at about `pixels` on its longer side. Null if it cannot be shown.
    public static Task<Bitmap?> Load(string path, int pixels)
    {
        var bucket = pixels <= 200 ? 200 : pixels <= 480 ? 480 : pixels <= 1000 ? 1000 : 1800;
        var key = bucket + "|" + path;
        return cache.GetOrAdd(key, _ =>
        {
            order.Enqueue(key);
            while (order.Count > Keep && order.TryDequeue(out var old)) cache.TryRemove(old, out Task<Bitmap?>? _);
            return Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    var jpeg = PhotoMerge.Imaging.PreviewJpeg(path, bucket);
                    if (jpeg == null) return null;
                    using var ms = new MemoryStream(jpeg);
                    return new Bitmap(ms);
                }
                catch { return (Bitmap?)null; }
                finally { gate.Release(); }
            });
        });
    }
}

/// A square (or `Fit`: whole-picture) view of one file's picture.
public sealed class ThumbControl : Border
{
    private readonly string path;
    private readonly Image image = new() { Stretch = Stretch.UniformToFill };
    private bool loaded;

    public ThumbControl(string path, double side, double radius = 6, bool fit = false, double? height = null)
    {
        this.path = path;
        Width = side; Height = height ?? side;
        CornerRadius = new CornerRadius(radius);
        ClipToBounds = true;
        if (fit) image.Stretch = Stretch.Uniform;
        this[!BackgroundProperty] = D.Res(D.Track);
        Child = image;
        AttachedToVisualTree += (_, _) => Start();
    }

    private async void Start()
    {
        if (loaded) return;
        loaded = true;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var px = (int)(Math.Max(Width, Height) * scale);
        var bmp = await Thumbs.Load(path, px);
        Dispatcher.UIThread.Post(() =>
        {
            if (bmp != null) image.Source = bmp;
            else Child = Icons.Make(System.IO.Path.GetExtension(path).ToLowerInvariant() is ".mov" or ".mp4" or ".m4v" ? "film" : "photo",
                                    Math.Min(Width, Height) * 0.4, D.Tertiary, 1.5);
        });
    }
}
