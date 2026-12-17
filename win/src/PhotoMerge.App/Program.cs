using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;

namespace PhotoMerge.App;

class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // dev aid: `PhotoMerge --shot out.png [seconds] [width height]` draws the window
        // off-screen and saves a picture of it, for looking at a pane without a display.
        var shot = Array.IndexOf(args, "--shot");
        if (shot >= 0 && shot + 1 < args.Length) return Shot(args[(shot + 1)..]);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static int Shot(string[] a)
    {
        var seconds = a.Length > 1 && double.TryParse(a[1], out var s) ? s : 3;
        var w = a.Length > 3 && int.TryParse(a[2], out var ww) ? ww : 1280;
        var h = a.Length > 3 && int.TryParse(a[3], out var hh) ? hh : 860;
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont().SetupWithoutStarting();
        var win = new MainWindow { Width = w, Height = h };
        win.Show();
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); }
        if (Environment.GetEnvironmentVariable("PM_SHOT_DO") is { } act) { App.DevAction(act); for (var i = 0; i < 60; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(30); } }
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        var frame = win.CaptureRenderedFrame();
        if (frame == null) { Console.Error.WriteLine("nothing was drawn"); return 1; }
        frame.Save(a[0]);
        return 0;
    }
}
