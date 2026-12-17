using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

/// The one engine the window shows.
public static class AppState
{
    public static readonly Engine Engine = new();
}

/// Every view of the app, each a function that builds its controls once; what
/// changes inside is bound to the engine (see `Ui`). One file per pane, as in the
/// macOS app's Sources/, with the SwiftUI struct names kept as method names.
public static partial class Views
{
    private static Engine engine => AppState.Engine;

    /// A count as a person writes it: 12,345.
    public static string Num(long n) => n.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

    internal static string? Env(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(v) ? null : v;
    }

    // MARK: - the window

    /// Keyed on the language too: switching it builds the window afresh, in the new
    /// language; the engine — what was read, chosen and is under way — carries on.
    public static Control ContentView() =>
        Switch(() => (engine.CatalogTrouble != null, engine.Advanced, Lang.Chinese), k =>
            k.Item1 ? CatalogTroubleView()
            // dev aid: PM_HELP=inline shows Help in the main window, for a screenshot
            : Env("PM_HELP") == "inline" ? HelpWindow()
            : k.Item2 ? AdvancedView() : GuidedView());

    /// The catalog — the app's own record of what it read and what you decided — would
    /// not open. The photographs are untouched; the record can be put aside and rebuilt.
    public static Control CatalogTroubleView()
    {
        var t = engine.CatalogTrouble!.Value;
        return EmptyState("externaldrive.badge.exclamationmark", L("PhotoMerge's records could not be opened"),
            L($"The file that holds what the app read and what you decided ({Paths.FileName(t.Url)}) would not open: {t.Why}. Your photos are not affected. You can put the file aside and start again — the folders you added are read afresh, and choices made so far are lost."),
            HStack(D.Space.S,
                Btn(L("Show the file"), () => Platform.Reveal(t.Url)),
                Btn(L("Put it aside and start again"), () => engine.StartFreshCatalog(), prominent: true))
        ).On(D.Canvas, new Thickness(D.Space.Xl));
    }

    /// Every pane, for those who want them all (View → Advanced Tools).
    public static Control AdvancedView()
    {
        var rows = new StackPanel { Spacing = 2, Margin = new Thickness(D.Space.S) };
        foreach (var t in TabInfo.AllCases)
        {
            var label = Text(Ldyn(t.RawValue()), 18);
            var count = Text(() => Count(t) is { } c ? $"{c}" : "", 15, tone: D.Tertiary);
            var row = Box(HStack(10, Icon(t.Icon(), 18, D.Accent), label, Spacer(), count).FillW(), radius: 8, pad: new Thickness(10, 8));
            row.Bind(r => { if (engine.Tab == t) r[!Border.BackgroundProperty] = D.Res(D.AccentSoft); else r.Background = Brushes.Transparent; });
            rows.Children.Add(row.OnTap(() => engine.Tab = t));
        }
        var sidebar = new DockPanel { Width = 215 };   // the Mac's ideal column width
        var back = BackToSteps(); DockPanel.SetDock(back, Dock.Top); sidebar.Children.Add(back);
        var foot = SidebarFooter(); DockPanel.SetDock(foot, Dock.Bottom); sidebar.Children.Add(foot);
        sidebar.Children.Add(rows);

        var pane = Switch(() => engine.Tab, t => t switch
        {
            Tab.Sources => SourcesView(),
            Tab.Groups => GroupsView(),
            Tab.Timeline => TimelineView(),
            Tab.Decisions => DecisionsView(),
            Tab.Write => WriteView(),
            Tab.Fill => FillView(),
            _ => DialsView(),
        }).FillW().FillH();

        var detail = new DockPanel();
        void Top(Control c) { DockPanel.SetDock(c, Dock.Top); detail.Children.Add(c); }
        void Bottom(Control c) { DockPanel.SetDock(c, Dock.Bottom); detail.Children.Add(c); }
        Top(Scoreboard()); Top(Divider());
        Bottom(StatusBar()); Bottom(Divider());
        detail.Children.Add(pane.On(D.Canvas));

        var all = new DockPanel();
        var side = sidebar.On(D.Bar); DockPanel.SetDock(side, Dock.Left); all.Children.Add(side);
        var line = VDivider(); DockPanel.SetDock(line, Dock.Left); all.Children.Add(line);
        all.Children.Add(detail);
        return all;
    }

    private static int? Count(Tab t) => t switch
    {
        Tab.Sources => engine.Sources.Count == 0 ? null : engine.Sources.Count,
        Tab.Groups => engine.Groups.Count == 0 ? null : engine.Groups.Count,
        _ => null,
    };

    /// The way back to the four steps, at the top of the sidebar where it cannot be
    /// missed — the sidebar is the side road, the steps are the main one.
    public static Control BackToSteps()
    {
        var b = Btn(L("Back to steps"), () => engine.Advanced = false, prominent: true, icon: "arrow.uturn.backward").FillW()
            .Tip(L("Return to Add photos → Duplicates → Time & place → Save (Ctrl+Alt+A). These panes show every detail; nothing here is lost."));
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        return VStack(Align.Stretch, 0, b.Pad(D.Space.M, D.Space.S, D.Space.M, D.Space.M), Divider());
    }

    public static Control SidebarFooter() =>
        VStack(Align.Start, 3,
            Divider().Pad(0, 0, 0, D.Space.Xs),
            IconLabel(L("Read-only until you save"), "lock.shield", 15),
            Text(L("Reviewing touches no file"), 15, tone: D.Tertiary)
        ).Pad(D.Space.M, 0, D.Space.M, D.Space.S);

    // MARK: - scoreboard

    /// The full row where it fits; smaller where it does not; and, in the narrowest
    /// window, scrolled sideways. It never pushes the page wider than the window,
    /// which cut off the sidebar and the right edge at the default size.
    public static Control Scoreboard() =>
        ViewThatFits(
            ScoreRow(compact: false),
            ScoreRow(compact: true),
            new ScrollViewer
            {
                Content = ScoreRow(compact: true),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            }
        ).FillW().On(D.Bar);

    private static Control ScoreRow(bool compact)
    {
        Engine.StatsState s() => engine.Stats;
        Control sep() => new Border { Width = 1, Height = compact ? 28 : 34, Margin = new Thickness(compact ? 10 : 18, 0), [!Border.BackgroundProperty] = D.Res(D.Quaternary) }.Top();
        Control group(params Control[] c) => HStack(Align.Start, compact ? 14 : 22, c);
        var estimated = HStack(Align.Start, 0, sep(), group(
            Metric(() => $"{s().InferredPlace + s().GuessedTime}", () => L("estimated"), () => D.Attention,
                   help: () => L($"{s().InferredPlace} places and {s().GuessedTime} dates the app worked out rather than read"),
                   compact: compact)))
            .Visible(() => s().InferredPlace + s().GuessedTime > 0);
        return HStack(Align.Start, 0,
            group(
                Metric(() => Num(s().Files), () => L("files"), compact: compact),
                Metric(() => Num(s().Assets), () => s().Assets == 1 ? L("photograph") : L("photographs"), compact: compact)),
            sep(),
            group(
                Metric(() => Num(s().Duplicates), () => L("duplicates"), () => s().Duplicates > 0 ? D.Attention : null,
                       help: () => L("Extra copies of a photograph you already have"), compact: compact),
                Metric(() => ByteString(s().WastedBytes), () => L("recoverable"), () => s().WastedBytes > 0 ? D.Attention : null, compact: compact)),
            sep(),
            group(
                Metric(() => $"{s().PctDated}%", () => L("dated"), fraction: () => s().PctDated / 100.0, compact: compact),
                Metric(() => $"{s().PctZoned}%", () => L("zone"), fraction: () => s().PctZoned / 100.0, compact: compact),
                Metric(() => $"{s().PctLocated}%", () => L("place"), fraction: () => s().PctLocated / 100.0, compact: compact)),
            estimated,
            Spacer()
        ).FillW().Pad(compact ? 16 : 20, D.Space.M);
    }

    // MARK: - status bar

    public static Control StatusBar()
    {
        Engine.ProgressState p() => engine.Progress;
        // When the current stage (or its total) began, and how far along it was: the
        // rate since then gives the time left.
        var clockKey = ""; var clockAt = DateTime.UtcNow; var clockDone = 0;
        string? timeLeftNow()
        {
            var q = p();
            var key = $"{q.Stage}|{q.Total}";
            if (key != clockKey) { clockKey = key; clockAt = DateTime.UtcNow; clockDone = q.Done; }
            return TimeLeft(q, clockAt, clockDone);
        }
        var running = HStack(D.Space.M,
            Spinner(),
            Text(() => StageLabel(p().Stage), 18, FontWeight.Medium),
            Meter(() => p().Fraction).Visible(() => p().Total > 0),
            Text(() => p().Total > 0 ? L($"{Num(p().Done)} of {Num(p().Total)}") : p().Done > 0 ? L($"{Num(p().Done)} files") : "", 15, tone: D.Secondary),
            Text(() => timeLeftNow() ?? "", 15, tone: D.Secondary).Visible(() => p().Total > 0 && timeLeftNow() != null),
            Spacer(),
            Btn(L("Stop"), () => engine.Cancel(), destructive: true)).FillW();
        var icon = Switch(() => engine.Notice != null ? 0 : p().Stage == "done" ? 1 : 2, k =>
            Icon(k == 0 ? "square.and.arrow.up" : k == 1 ? "checkmark.circle.fill" : "info.circle", 16, k == 2 ? D.Tertiary : D.Keep));
        var idle = HStack(D.Space.M,
            icon,
            Text(() => engine.Notice ?? (p().Stage == "done"
                    ? L("Finished. Nothing was written — every file is exactly as you left it.")
                    : p().Stage == "cancelled"
                    ? L("Stopped. Everything read so far is kept — Analyse (Ctrl+R) reads only the rest.")
                    : p().Stage == "written"
                    ? L("Finished. Every file written was read back and verified.")
                    : L("Reading and reviewing change no file. Saving does only what you choose there.")), 15, tone: D.Secondary).Truncate().Grow()).FillW();
        return Switch(() => p().Running, r => r ? running : idle).On(D.Bar, new Thickness(20, 8));
    }

    /// "about 4 minutes left", once there is enough of a run to judge by; nothing
    /// for a run that will be over in a few seconds anyway.
    private static string? TimeLeft(Engine.ProgressState p, DateTime at, int done)
    {
        var elapsed = (DateTime.UtcNow - at).TotalSeconds; var did = p.Done - done;
        if (!(p.Total > 0 && elapsed > 5 && did > 0 && p.Done < p.Total)) return null;
        var rest = (double)(p.Total - p.Done) * elapsed / did;
        if (rest < 20) return null;
        if (rest < 90) return L("about a minute left");
        var m = (int)Math.Round(rest / 60, MidpointRounding.AwayFromZero);
        if (m < 120) return L($"about {m} minutes left");
        return L($"about {(int)Math.Round(rest / 3600, MidpointRounding.AwayFromZero)} hours left");
    }

    private static string StageLabel(string s) => s switch
    {
        "scanning" => L("Looking for files"),
        "reading" => L("Reading photographs"),
        "grouping" => L("Finding duplicates"),
        "resolving" => L("Working out dates and places"),
        "stopping" => L("Stopping after the current batch…"),
        "writing" => L("Writing and verifying the merged copy"),
        "moving" => L("Moving into the clean library, checking each file"),
        "" => "",
        _ => char.ToUpperInvariant(s[0]) + s[1..],
    };

    // MARK: - language

    /// Raised when the language on screen changes, for what is not under
    /// `ContentView`: the window's title and its menus.
    public static event Action? LanguageChanged;

    /// Switch at once, whatever is under way: nothing restarts and work in progress
    /// carries on. The window is built afresh in the new language (`ContentView` is
    /// keyed on it); the engine keeps everything read and chosen.
    public static void SwitchLanguage(Lang.Choice c)
    {
        if (Lang.Set(c)) { LanguageChanged?.Invoke(); Ui.Invalidate(); }
    }
}

/// The main window: a menu bar, and under it whichever of the guided or advanced views is on.
public sealed class MainWindow : Window
{
    private static Engine engine => AppState.Engine;

    public MainWindow()
    {
        Title = L("PhotoMerge");
        // Opens taller than the minimum where the screen allows: the review cards and
        // the Save step both need the height.
        Width = 1100; Height = 800; MinWidth = 1000; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 20;   // the default for anything unstyled
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://PhotoMerge/PhotoMerge.ico"))); } catch { }
        this[!BackgroundProperty] = D.Res(D.Canvas);

        menu = BuildMenu();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Add(menu);
        root.Children.Add(Views.ContentView());
        Content = root;

        // The title and the menus are outside `ContentView`: relabel them here.
        Action relabel = () => Avalonia.Threading.Dispatcher.UIThread.Post(Relabel);
        Views.LanguageChanged += relabel;
        Closed += (_, _) => Views.LanguageChanged -= relabel;
        // dev aid: PM_SHOT_DO=lang-zh (or lang-en, lang-system) switches as the menu does
        Views.DevActions["lang-zh"] = () => Views.SwitchLanguage(Lang.Choice.ZhHans);
        Views.DevActions["lang-en"] = () => Views.SwitchLanguage(Lang.Choice.En);
        Views.DevActions["lang-system"] = () => Views.SwitchLanguage(Lang.Choice.System);

        Bind(new KeyGesture(Key.R, KeyModifiers.Control), () => { if (CanAnalyse) engine.Analyse(); });
        Bind(new KeyGesture(Key.OemPeriod, KeyModifiers.Control), () => { if (engine.Progress.Running) engine.Cancel(); });
        Bind(new KeyGesture(Key.E, KeyModifiers.Control), Export);
        Bind(new KeyGesture(Key.A, KeyModifiers.Control | KeyModifiers.Alt), () => engine.Advanced = !engine.Advanced);
        Bind(new KeyGesture(Key.Z, KeyModifiers.Control), () => engine.Undo());
        Bind(new KeyGesture(Key.Z, KeyModifiers.Control | KeyModifiers.Shift), () => engine.Redo());
        Bind(new KeyGesture(Key.Y, KeyModifiers.Control), () => engine.Redo());
        Bind(new KeyGesture(Key.F1), () => Views.ShowHelp());
        for (var i = 0; i < TabInfo.AllCases.Length; i++)
        {
            var t = TabInfo.AllCases[i];
            Bind(new KeyGesture(Key.D1 + i, KeyModifiers.Control), () => { engine.Advanced = true; engine.Tab = t; });
        }

        Opened += (_, _) =>
        {
            engine.Open();
            if (Views.Env("PM_HELP") == "1") Views.ShowHelp();
            // A development launch (PM_* set) must not use up the person's welcome;
            // PM_WELCOME=1 shows it without marking it seen.
            if (Views.Env("PM_WELCOME") == "1") { Views.ShowWelcome(); return; }
            foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
                if (e.Key is string k && k.StartsWith("PM_", StringComparison.Ordinal)) return;
            if (!Prefs.Bool("welcomed")) { Prefs.Set("welcomed", true); Views.ShowWelcome(); }
        };
    }

    private readonly DockPanel root = new();
    private Menu menu;

    private void Relabel()
    {
        Title = L("PhotoMerge");
        var i = root.Children.IndexOf(menu);
        root.Children.Remove(menu);
        menu = BuildMenu();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Insert(Math.Max(0, i), menu);
    }

    private static bool CanAnalyse => engine.Sources.Count > 0 && !engine.Progress.Running;

    private void Bind(KeyGesture gesture, Action action) =>
        KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = new Do(() => { action(); Ui.Invalidate(); }) });

    private static async void Export()
    {
        if (engine.Stats.Assets == 0) return;
        var path = await Dialogs.SaveFile(L("Export findings"), L("PhotoMerge findings.csv"), (L("CSV (one row per photograph)"), "csv"), ("JSON", "json"));
        if (path != null) engine.ExportFindings(path);
    }

    private static MenuItem Item(string header, Action action, string? gesture = null, Func<bool>? enabled = null)
    {
        var m = new MenuItem { Header = header, Command = new Do(() => { action(); Ui.Invalidate(); }), Tag = enabled };
        if (gesture != null) m.InputGesture = KeyGesture.Parse(gesture);
        return m;
    }

    /// A menu's title with its access key: "_File" in English, "文件(_F)" in Chinese.
    private static string TopHeader(string shown, string english) =>
        shown == english ? "_" + english : $"{shown}(_{english[0]})";

    private Menu BuildMenu()
    {
        var undo = Item(L("Undo"), () => engine.Undo(), "Ctrl+Z", () => engine.UndoManager.CanUndo);
        var redo = Item(L("Redo"), () => engine.Redo(), "Ctrl+Y", () => engine.UndoManager.CanRedo);
        var advanced = Item(L("Advanced Tools"), () => engine.Advanced = !engine.Advanced, "Ctrl+Alt+A");
        advanced.ToggleType = MenuItemToggleType.CheckBox;

        var file = new MenuItem { Header = TopHeader(L("File"), "File") };
        file.Items.Add(Item(L("Export Findings…"), Export, "Ctrl+E", () => engine.Stats.Assets > 0));
        file.Items.Add(new Separator());
        file.Items.Add(Item(L("Exit"), Close));

        var edit = new MenuItem { Header = TopHeader(L("Edit"), "Edit") };
        edit.Items.Add(undo); edit.Items.Add(redo);

        var analysis = new MenuItem { Header = TopHeader(L("Analysis"), "Analysis") };
        analysis.Items.Add(Item(L("Analyse"), () => engine.Analyse(), "Ctrl+R", () => CanAnalyse));
        analysis.Items.Add(Item(L("Stop"), () => engine.Cancel(), "Ctrl+OemPeriod", () => engine.Progress.Running));

        var view = new MenuItem { Header = TopHeader(L("View"), "View") };
        view.Items.Add(advanced);
        view.Items.Add(new Separator());
        for (var i = 0; i < TabInfo.AllCases.Length; i++)
        {
            var t = TabInfo.AllCases[i];
            view.Items.Add(Item(Ldyn(t.RawValue()), () => { engine.Advanced = true; engine.Tab = t; }, $"Ctrl+D{i + 1}"));
        }
        // After the settings, as on the Mac (where it follows Settings… in the app
        // menu). Named in both languages, so it can be found from either.
        var language = new MenuItem { Header = "Language · 语言" };
        var choices = new List<(MenuItem Item, Lang.Choice Choice)>();
        foreach (var c in new[] { Lang.Choice.System, Lang.Choice.En, Lang.Choice.ZhHans })
        {
            var label = c switch { Lang.Choice.System => L("Same as Windows"), Lang.Choice.En => "English", _ => "简体中文" };
            var it = Item(label, () => Views.SwitchLanguage(c));
            it.ToggleType = MenuItemToggleType.Radio;
            it.GroupName = "language";
            choices.Add((it, c));
            language.Items.Add(it);
        }
        language.SubmenuOpened += (_, _) => { var now = Lang.ChoiceValue; foreach (var (it, c) in choices) it.IsChecked = c == now; };
        view.Items.Add(new Separator());
        view.Items.Add(language);

        var help = new MenuItem { Header = TopHeader(L("Help"), "Help") };
        help.Items.Add(Item(L("PhotoMerge Help"), () => Views.ShowHelp(), "F1"));
        help.Items.Add(Item(L("About PhotoMerge"), () => Views.ShowAbout()));

        // Titles and availability are settled each time a menu opens.
        void Refresh(MenuItem top)
        {
            top.SubmenuOpened += (_, _) =>
            {
                undo.Header = engine.UndoManager.CanUndo ? L($"Undo {engine.UndoManager.UndoActionName}") : L("Undo");
                redo.Header = engine.UndoManager.CanRedo ? L($"Redo {engine.UndoManager.RedoActionName}") : L("Redo");
                advanced.IsChecked = engine.Advanced;
                foreach (var it in top.Items) if (it is MenuItem m && m.Tag is Func<bool> on) m.IsEnabled = on();
            };
        }
        var menu = new Menu { FontSize = 14 };
        foreach (var top in new[] { file, edit, analysis, view, help }) { Refresh(top); menu.Items.Add(top); }
        menu[!Menu.BackgroundProperty] = D.Res(D.Bar);
        return menu;
    }

    private sealed class Do : System.Windows.Input.ICommand
    {
        private readonly Action run;
        public Do(Action run) { this.run = run; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }
}

public static partial class Views
{
    /// Hooks a view registers so `--shot` can press something before the picture (PM_SHOT_DO=name).
    public static readonly Dictionary<string, Action> DevActions = new();
    public static void DevAction(string what) { if (DevActions.TryGetValue(what, out var a)) { a(); Ui.Invalidate(); } }
}
