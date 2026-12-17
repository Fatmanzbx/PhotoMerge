using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

/// The system's file dialogs, and the app's own small ones.
public static class Dialogs
{
    public static Window? Main =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// Choose one or more folders. Empty if cancelled.
    public static async Task<List<string>> PickFolders(string title, bool multiple)
    {
        var w = Main;
        if (w == null) return new();
        var r = await w.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = multiple });
        return r.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
    }

    /// Choose where to save a file. Null if cancelled. `types` are (name, extension) pairs.
    public static async Task<string?> SaveFile(string title, string suggestedName, params (string Name, string Ext)[] types)
    {
        var w = Main;
        if (w == null) return null;
        var r = await w.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = suggestedName, ShowOverwritePrompt = true,
            DefaultExtension = types.Length > 0 ? types[0].Ext : null,
            FileTypeChoices = types.Select(t => new FilePickerFileType(t.Name) { Patterns = new[] { "*." + t.Ext } }).ToList(),
        });
        return r?.TryGetLocalPath();
    }

    /// A window over the main one, closed by its own buttons (SwiftUI's `.sheet`).
    /// `content` is given a function that closes the sheet.
    public static Task Sheet(string title, Func<Action, Control> content, double width = 640, double height = double.NaN, bool resizable = false)
    {
        var owner = Main;
        var w = new Window
        {
            Title = title, Width = width, CanResize = resizable,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            SizeToContent = double.IsNaN(height) ? SizeToContent.Height : SizeToContent.Manual,
        };
        if (!double.IsNaN(height)) w.Height = height;
        w[!Window.BackgroundProperty] = D.Res(D.Canvas);
        w.Content = content(() => w.Close());
        w.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) w.Close(); };
        return owner != null ? w.ShowDialog(owner) : Task.Run(() => { });
    }

    /// Ask before something that matters. True if the person pressed `ok`.
    /// `cancel` defaults to "Cancel", in the language chosen.
    public static async Task<bool> Confirm(string title, string message, string ok, string? cancel = null, bool destructive = false)
    {
        cancel ??= L("Cancel");
        var result = false;
        await Sheet(title, close => VStack(Align.Start, D.Space.L,
            Text(title, 24, FontWeight.SemiBold).Wrap(),
            Text(message, 18, tone: D.Secondary).Wrap(),
            HStack(D.Space.M, Spacer(),
                Btn(cancel, close),
                Btn(ok, () => { result = true; close(); }, prominent: !destructive, destructive: destructive)).FillW()
        ).Pad(D.Space.Xl), width: 520);
        return result;
    }
}
