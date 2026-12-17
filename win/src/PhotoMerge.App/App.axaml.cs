using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace PhotoMerge.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // dev aid: PM_DARK=1 shows the dark appearance for one launch
        if (Environment.GetEnvironmentVariable("PM_DARK") != null) RequestedThemeVariant = ThemeVariant.Dark;
        Engine.Dispatch = a => Dispatcher.UIThread.Post(a);
        AppState.Engine.Changed += Ui.Invalidate;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    /// dev aid for `--shot`: something to do before the picture is taken.
    public static void DevAction(string what) => Views.DevAction(what);
}
