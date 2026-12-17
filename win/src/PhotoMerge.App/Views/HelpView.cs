using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

// MARK: - help, offline

public sealed record HelpTopic(string Id, string Title, string Icon, string Body);

public static class HelpContent
{
    // worked out each time: the language may have changed
    public static HelpTopic[] Topics => new HelpTopic[]
    {
        new("start", L("Getting started"), "sparkles", L("""
        PhotoMerge tidies a photo collection in four steps, across the top of the window.

        **1 · Add photos.** Drag folders into the window, or choose them. A Google Takeout, an old backup drive, a folder of phone photos — as many as you like. PhotoMerge starts reading at once and shows results as it goes. You can quit at any time; it carries on where it stopped.

        **2 · Duplicates.** Every photo it has more than one copy of, with the copy it keeps and why. The kept copy takes its date, time zone and place from all its copies together. *How alike is a duplicate?* sets how loosely photos are matched, tried on your photos before you apply it. Look-alikes it will not decide on its own — one shot, edited — wait under *Edited copies* for your say.

        **3 · Time & place.** *Worked out for you* shows how many photos have a date, a time zone and a place, the few things put to you (a time that contradicts its place, a day whose zone is unclear), and how far a photo without GPS may borrow a place. Places the app worked out — from photos of the same day, a photo near in time, or the same folder — are gathered by area (50 km) so you can look them over: if a few are wrong, give them their real place under *Fill in by hand* first (they leave the area), then *Accept all* for the rest. *Fill in by hand* is a grid of the photos still missing a date or a place, and of those with a worked-out place: select many at once and give them a day, a place, or both. Take steps 2 and 3 in either order, as often as you like. All of this is optional: Save is open as soon as your photos are read.

        **4 · Save.** Either a clean new library, or a tidy-up in place. Nothing is changed before this step.

        **Installing.** There is nothing to install: unzip the download and run PhotoMerge.exe. Windows SmartScreen may warn the first time, because the app is not signed — choose *More info*, then *Run anyway*.
        """)),
        new("dupes", L("Duplicates and edited copies"), "square.on.square", L("""
        **Duplicates** are copies of one photo — the same file saved twice, or re-saved at a different size or quality. PhotoMerge keeps the best copy of each (the most pixels, then the copy that names its camera and is in the format it was taken in, then the largest file) and treats the rest as extras. To keep a different one, open the group and choose *Keep this one instead*, or press its number key. A Live Photo's motion clip is kept with its photo.

        Two photos taken a second apart are never duplicates, however alike: every copy of one photo shares the moment it was taken, and burst frames do not.

        **Edited copies** are one shot that was cropped, filtered or brightened. Whether an edit is "the same photo" is your call, so PhotoMerge asks. *Compare* shows them side by side or flipped in one frame, which is how a difference becomes visible.
        """)),
        new("time", L("Dates and time zones"), "clock", L("""
        Most photos record when they were taken. Some record only the clock time without saying where in the world that clock was — the time zone — and some record nothing.

        PhotoMerge reads everything a file offers, and fills gaps from evidence: a Google Takeout sidecar, the filename, other photos taken nearby that day. Anything worked out rather than read is marked **Estimated**, in orange.

        **Photos showing the wrong time** record a time zone that cannot be right: not the one clocks showed where they were taken, or not the one on photos taken at the same place and minute. A camera left on home time for a whole trip shows up here. Correcting keeps the moment each was taken and fixes the clock.

        **Unclear days** have photos whose time zone the evidence cannot settle. PhotoMerge suggests the likeliest; you choose.
        """)),
        new("place", L("Places"), "mappin.and.ellipse", L("""
        A photo with GPS knows where it was taken. For one without, PhotoMerge looks for a photo taken nearby in time on the same day, or a folder whose photos were all taken in one spot. Places found this way are marked **Estimated**.

        Places are shown by the nearest town, from a list of 34,000 cities built into the app — no internet is used. Far from any town, the coordinates are shown instead.

        To place many photos at once, see *Filling in by hand*.
        """)),
        new("fill", L("Filling in by hand"), "square.and.pencil", L("""
        *Fill in* shows every photo without a date or a place.

        **Select** as in File Explorer: click one; Ctrl-click to add or remove; Shift-click to select a range.

        **Give them a day and a place.** Type a city — "Lisbon", "東京" — or coordinates copied from a map app, and apply to everything selected. A day has no time of day, so a saved copy records it as noon.

        What you enter only fills gaps: a date or GPS a file records is never replaced.
        """)),
        new("save", L("Saving the result"), "square.and.arrow.down", L("""
        **Save a clean library** writes a new folder with one file per photo, named by when it was taken (2019/07/20190714_120000.jpg), duplicates left out, and dates, time zones and places written into each file. Every file is read back and checked against its original before it counts.

        You choose what happens to the originals. **Keep them** makes a copy and changes nothing in your folders; it needs free space for the whole clean library. **Move** is for when space is short: extra copies are removed first, and each original leaves only after its clean copy has been written and checked, so the space in use stays about level. Originals can be removed outright (least space, cannot be brought back) or sent to the Recycle Bin (can be put back, but the Recycle Bin keeps their space until emptied). Copies that only look the same are removed only if you say so. A move that is stopped can be continued. Nothing is ever taken out of a Photos library.

        **Tidy in place** moves the extra copies to the Recycle Bin, where you can put them back. A copy is moved only if the one being kept is still there and unchanged, so the last copy of a photo is never moved. A copy on a drive without a Recycle Bin — a network share, a memory card — is left where it is rather than deleted. Photos inside a Mac's Photos library are never moved — that would damage the library.
        """)),
        new("undo", L("Undo and safety"), "arrow.uturn.backward", L("""
        **Ctrl+Z undoes** any choice — a correction, a time zone, what you filled in, the copy to keep, moving copies to the Recycle Bin — and Ctrl+Y redoes it. Both are in the Edit menu.

        Reading and reviewing never change a file you added. Decisions are kept in PhotoMerge's own catalog, in %LOCALAPPDATA%\PhotoMerge, and only *Save* does anything to your folders — and only what you choose there: a new folder beside your originals, your originals moved into it, or extras moved to the Recycle Bin. Removing originals outright is the one choice that cannot be undone, and it asks first.
        """)),
        new("privacy", L("Privacy"), "lock.shield", L("""
        PhotoMerge works entirely on your PC. It does not connect to the internet, send photos anywhere, or use an online service to recognise places or faces. Place names come from a list inside the app.
        """)),
        new("advanced", L("Advanced tools"), "slider.horizontal.3", L("""
        View → Advanced Tools (Ctrl+Alt+A), or *All panes* at the top right, shows every pane with a sidebar: the reasoning behind any photo's date and place (*Decisions*), matching and place settings with a preview of their effect (*Settings*), the timeline, exclusions, place rules and exports. *Back to steps*, at the top of the sidebar, returns to the four steps. Both are the same app; nothing is lost between them.

        **In the menus.** File → Export Findings (Ctrl+E). Edit → Undo (Ctrl+Z) and Redo (Ctrl+Y). Analysis → Analyse (Ctrl+R) and Stop (Ctrl+.). View → Advanced Tools, and each pane by name (Ctrl+1…Ctrl+7). Help → PhotoMerge Help (F1).
        """)),
        new("credits", L("Acknowledgements"), "heart", L("""
        **Place names** from GeoNames (https://www.geonames.org), licensed under Creative Commons Attribution 4.0.

        **Writing metadata** uses ExifTool by Phil Harvey (https://exiftool.org), free software under the same terms as Perl (GPL or Artistic License), included unmodified as a separate program.

        **Reading pictures** uses ImageMagick, through Magick.NET. **Video frames** are read with FFmpeg, included as a separate program. **Icons** are from Lucide (ISC License). **The interface** is built with Avalonia.
        """)),
    };
}

public static partial class Views
{
    /// A paragraph of the help text: `**bold**` and `*italic*`, as the Mac app's
    /// `AttributedString(markdown:)` shows them.
    private static TextBlock Markdown(string para, double size, string tone = D.Primary)
    {
        var t = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, LineSpacing = 3 };
        t[!TextBlock.ForegroundProperty] = D.Res(tone);
        var inlines = new InlineCollection();
        bool bold = false, italic = false;
        var run = new System.Text.StringBuilder();
        void flush()
        {
            if (run.Length == 0) return;
            inlines.Add(new Run(run.ToString())
            {
                FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            });
            run.Clear();
        }
        for (var i = 0; i < para.Length; i++)
        {
            if (para[i] == '*')
            {
                flush();
                if (i + 1 < para.Length && para[i + 1] == '*') { bold = !bold; i++; }
                else italic = !italic;
            }
            else run.Append(para[i]);
        }
        flush();
        t.Inlines = inlines;
        return t;
    }

    public static Control HelpWindow()
    {
        var selection = new State<string>("start");
        // a plain two-column layout
        var topics = HelpContent.Topics;
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(D.Space.S) };
        foreach (var t in topics)
        {
            var row = Box(HStack(10, Icon(t.Icon, 18, D.Accent), Text(t.Title, 17).Wrap().Grow()).FillW(), radius: 8, pad: new Thickness(10, 8));
            row.Bind(r => { if (selection.Value == t.Id) r[!Border.BackgroundProperty] = D.Res(D.AccentSoft); else r.Background = Brushes.Transparent; });
            list.Children.Add(row.OnTap(() => selection.Value = t.Id));
        }
        var sidebar = Scroll(list).On(D.Bar);
        sidebar.Width = 240;

        var detail = Switch(() => selection.Value, id =>
        {
            if (topics.FirstOrDefault(x => x.Id == id) is not { } t) return null;
            var col = new Flex { Orientation = Orientation.Vertical, Spacing = D.Space.M };
            col.Children.Add(HStack(D.Space.M, Icon(t.Icon, 33, D.Primary), Text(t.Title, 33, FontWeight.SemiBold).Wrap().Grow()).FillW());
            foreach (var para in t.Body.Replace("\r\n", "\n").Split("\n\n"))
                col.Children.Add(Markdown(para.Trim(), 22).FillW());
            col.Margin = new Thickness(28);
            col.MaxWidth = 620;
            col.HorizontalAlignment = HorizontalAlignment.Left;
            return Scroll(col);
        }).FillW().FillH().On(D.Surface);

        var all = new DockPanel { MinWidth = 720, MinHeight = 480 };
        DockPanel.SetDock(sidebar, Dock.Left); all.Children.Add(sidebar);
        var line = VDivider(); DockPanel.SetDock(line, Dock.Left); all.Children.Add(line);
        all.Children.Add(detail);
        return all;
    }

    /// The Help window, created on first use and brought forward after that.
    private static Window? helpWindow;

    public static void ShowHelp()
    {
        if (helpWindow == null)
        {
            var w = new Window
            {
                Title = L("PhotoMerge Help"), Width = 820, Height = 560, MinWidth = 720, MinHeight = 480,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, FontSize = 20,
                Content = HelpWindow(),
            };
            w[!Window.BackgroundProperty] = D.Res(D.Canvas);
            if (Dialogs.Main?.Icon is { } icon) w.Icon = icon;
            // After a language switch: the title, and the contents drawn afresh in the new language.
            void retitle() { w.Title = L("PhotoMerge Help"); w.Content = HelpWindow(); }
            LanguageChanged += retitle;
            w.Closed += (_, _) => { helpWindow = null; LanguageChanged -= retitle; };
            helpWindow = w;
            if (Dialogs.Main is { } owner) w.Show(owner); else w.Show();
            return;
        }
        if (helpWindow.WindowState == WindowState.Minimized) helpWindow.WindowState = WindowState.Normal;
        helpWindow.Activate();
    }

    // MARK: - welcome, once

    /// The app's own picture, as the Mac app shows `NSApp.applicationIconImage`.
    private static Control AppMark(double side)
    {
        try
        {
            var uri = new Uri("avares://PhotoMerge/PhotoMerge.ico");
            if (AssetLoader.Exists(uri))
            {
                using var s = AssetLoader.Open(uri);
                return new Image { Source = new Bitmap(s), Width = side, Height = side };
            }
        }
        catch { }
        var b = Box(Icon("photo.on.rectangle.angled", side * 0.56, D.OnAccent, 1.6).Center(), D.Accent, radius: side * 0.22);
        b.Width = side; b.Height = side;
        return b;
    }

    public static Control WelcomeSheet(Action dismiss)
    {
        Control row(string icon, string title, string text) =>
            HStack(Align.Start, D.Space.M,
                new Panel { Width = 34, Children = { Icon(icon, 33, D.Accent, 1.6) } },
                VStack(Align.Start, 2,
                    Text(title, 22, FontWeight.SemiBold).Wrap(),
                    Text(text, 18, tone: D.Secondary).Wrap()).Grow()).FillW();

        var start = Btn(L("Get started"), dismiss, prominent: true);
        start.IsDefault = true;
        return VStack(D.Space.L,
            AppMark(72),
            Text(L("Welcome to PhotoMerge"), 36, FontWeight.SemiBold).Wrap().Centered(),
            VStack(Align.Stretch, D.Space.M,
                // Windows: no Photos library of the person's own to name
                row("photo.on.rectangle.angled", L("Add your photos"), L("Folders, drives, a Google Takeout, a phone backup.")),
                row("square.on.square", L("Sort out duplicates"), L("The best copy of each is kept, with what every copy knew.")),
                row("calendar.badge.clock", L("Dates and places, if you like"), L("Worked out for you where it can be. Fill in the rest by hand, or skip it.")),
                row("lock.shield", L("Nothing changes until you save"), L("Every choice can be undone with Ctrl+Z. Nothing leaves your PC."))).FillW(),
            start
        ).Pad(32);
    }

    public static void ShowWelcome() => Dialogs.Sheet(L("Welcome to PhotoMerge"), WelcomeSheet, width: 520);

    // MARK: - about

    /// What the Mac app's standard About panel shows: the name, the version, a line, the credits.
    public static Control AboutSheet(Action dismiss)
    {
        var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = version.IndexOf('+');          // "1.0.2+<commit>": the commit is not for people
        if (plus >= 0) version = version[..plus];
        var ok = Btn(L("OK"), dismiss);
        ok.IsDefault = true;
        return VStack(D.Space.M,
            AppMark(64),
            VStack(2,
                Text("PhotoMerge", 26, FontWeight.SemiBold),
                version.Length == 0 ? null : Text(L($"Version {version}"), 15, tone: D.Secondary)),
            Text(L("Tidies photo collections on your PC — offline."), 18).Wrap().Centered(),
            Text(L("Place names: GeoNames, CC BY 4.0.\nMetadata: ExifTool by Phil Harvey.\nImages: ImageMagick (Magick.NET).\nVideo frames: FFmpeg.\nIcons: Lucide (ISC).\nInterface: Avalonia."), 15, tone: D.Secondary).Wrap().Centered(),
            ok
        ).Pad(D.Space.Xl);
    }

    public static void ShowAbout() => Dialogs.Sheet(L("About PhotoMerge"), AboutSheet, width: 420);

    /// dev aids for `--shot`, registered by a pane that is on screen: the welcome and
    /// About sheets put in the window's place (PM_SHOT_DO=welcome, about).
    private static void HelpShots(Control anchor)
    {
        DevActions["welcome"] = () => ShowSheet(anchor, L("Welcome to PhotoMerge"), WelcomeSheet, width: 520);
        DevActions["about"] = () => ShowSheet(anchor, L("About PhotoMerge"), AboutSheet, width: 420);
    }

    // MARK: - a tip, shown once

    /// A single sentence at the moment it is useful, dismissed for good once read
    /// (short, actionable tips instead of a tutorial).
    public static Control TipBanner(string id, string icon, string text)
    {
        var dismissed = new State<bool>(Prefs.Bool("tip." + id));
        var close = PlainBtn(Icon("xmark", 15, D.Secondary), () => { Prefs.Set("tip." + id, true); dismissed.Value = true; })
            .Tip(L("Don't show this tip again"));
        Avalonia.Automation.AutomationProperties.SetName(close, L("Dismiss this tip"));
        return Box(HStack(D.Space.S,
                Icon(icon, 18, D.Accent),
                Text(text, 18).Wrap().Grow(),
                close).FillW(),
            D.AccentSoft, radius: D.Radius.Small, pad: new Thickness(D.Space.M, D.Space.S))
            .FillW().Visible(() => !dismissed.Value);
    }
}
