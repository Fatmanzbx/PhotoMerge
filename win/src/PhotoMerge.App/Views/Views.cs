using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

public static partial class Views
{
    // MARK: - sources

    public static Control SourcesView()
    {
        async void pick()
        {
            var folders = await Dialogs.PickFolders(L("Choose folders to analyse. They are only read, never changed."), multiple: true);
            if (folders.Count == 0) return;
            foreach (var f in folders) engine.AddSource(f);
            engine.Analyse();
            Ui.Invalidate();
        }

        // One click used to forget a whole analysed library, without a word.
        async void clear()
        {
            var n = engine.Sources.Count;
            if (!await Dialogs.Confirm(L($"Forget all {n} source{(n == 1 ? "" : "s")}?"),
                    L("Everything read from them is forgotten, and reading them again takes as long as the first time. Your folders and photos are not touched."),
                    L("Forget all"), L("Cancel"), destructive: true)) return;
            engine.RemoveAll();
            Ui.Invalidate();
        }

        // The window has no toolbar on Windows: the pane's actions sit in a bar along its top.
        var toolbar = HStack(D.Space.S,
            Spacer(),
            Btn(L("Add folder"), pick, icon: "plus").Disabled(() => engine.Progress.Running),
            Btn(L("Analyse"), () => engine.Analyse(), prominent: true, icon: "sparkle.magnifyingglass")
                .Disabled(() => engine.Sources.Count == 0 || engine.Progress.Running),
            Btn(L("Clear"), clear, icon: "trash", destructive: true)
                .Tip(L("Forget every source and what was read from it. No folder is touched."))
                .Disabled(() => engine.Progress.Running || engine.Sources.Count == 0)
        ).FillW().On(D.Bar, new Thickness(20, D.Space.S));

        var body = Switch(() => engine.Sources.Count == 0, empty => empty
            ? EmptyState("folder.badge.plus",
                L("Add the folders that hold your photographs"),
                L("A Google Takeout, an old library, a folder of phone dumps — anything. PhotoMerge reads them and reports what it finds. It never moves, changes or deletes a file."),
                Btn(L("Choose folders…"), pick, prominent: true, icon: "plus").Pad(0, D.Space.Xs, 0, 0))
            : Scroll(VStack(Align.Stretch, D.Space.S,
                Switch(() => engine.Progress.Running ? 0 : engine.SourceInfos.Sum(i => i.Unread),
                       unread => unread > 0 ? ResumeBanner(unread) : null)
                    .Visible(() => !engine.Progress.Running && engine.SourceInfos.Any(i => i.Unread > 0)),
                Switch(() => engine.Sources.Count, n => SectionLabel(L($"{n} source{(n == 1 ? "" : "s")}")))
                    .Left().Pad(0, D.Space.S, 0, 0),
                ForEach(() => engine.SourceInfos, i => i.Id, SourceCard, new Flex { Orientation = Orientation.Vertical, Spacing = D.Space.S })
            ).Pad(20)));

        // Folders can be dropped anywhere on the pane.
        var pane = new Border { Background = Brushes.Transparent, Child = body };
        DragDrop.SetAllowDrop(pane, true);
        pane.AddHandler(DragDrop.DragEnterEvent, (_, e) => { e.DragEffects = DragDropEffects.Copy; });
        pane.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = DragDropEffects.Copy; });
        pane.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var dirs = (e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>())
                .Select(f => f.TryGetLocalPath()).Where(p => p != null && Directory.Exists(p)).Select(p => p!).ToList();
            if (dirs.Count == 0 || engine.Progress.Running) return;
            foreach (var d in dirs) engine.AddSource(d);
            engine.Analyse();
            Ui.Invalidate();
        });

        return Docked(new[] { toolbar, Divider() }, pane);
    }

    public static Control ResumeBanner(int unread) =>
        Box(HStack(D.Space.M,
                Icon("pause.circle.fill", 26, D.Attention),
                VStack(Align.Start, 2,
                    Text(L($"{unread} file{(unread == 1 ? "" : "s")} found but not read yet"), 22, FontWeight.SemiBold).Wrap(),
                    Text(L("The last run stopped part-way. Everything read so far is kept; continuing reads only the rest."), 15, tone: D.Secondary).Wrap()).Grow(),
                Btn(L("Continue"), () => engine.Analyse(), prominent: true)).FillW(),
            D.AttentionSoft, radius: D.Radius.Card, pad: new Thickness(D.Space.M)).FillW();

    private static string[] ExclusionPresets => new[] { L("Screenshots"), L("WhatsApp Images"), L("Thumbnails"), "*.png", "*.gif", ".trashed-*" };

    private static string[] LinesOf(string text) => text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

    /// A button at the size of small text (`.controlSize(.regular)`).
    private static Button SmallBtn(string label, Action action, bool prominent = false, string? icon = null)
    {
        var b = Btn(label, action, prominent: prominent, icon: icon);
        b.FontSize = 15; b.Padding = new Thickness(10, 5); b.CornerRadius = new CornerRadius(8);
        return b;
    }

    /// One line, cut at its head, so the end of a long path stays readable.
    private static TextBlock TruncateHead(this TextBlock t)
    {
        t.MaxLines = 1; t.TextTrimming = TextTrimming.LeadingCharacterEllipsis;
        return t;
    }

    public static Control SourceCard(Engine.SourceInfo info)
    {
        var editing = new State<bool>(false);
        var name = Paths.FileName(info.Path);
        DevActions["sources-exclude"] = () => editing.Value = true;

        Control fact(string v, string label, string tint = D.Secondary)
        {
            var row = HStack(3, Text(v, 20, FontWeight.SemiBold, tint), label.Length == 0 ? null : Text(label, 20, tone: tint));
            row.Margin = new Thickness(0, 0, D.Space.M, 0);
            return row;
        }

        // The facts wrap onto a second line where the card is too narrow for them all.
        WrapPanel? facts = null;
        if (info.Files > 0)
        {
            facts = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            facts.Children.Add(fact(Num(info.Images), L("photos")));
            facts.Children.Add(fact(Num(info.Videos), L("videos")));
            facts.Children.Add(fact(ByteString(info.Bytes), ""));
            if (info.Earliest is { } a && info.Latest is { } b)
            {
                string year(string s) => s.Length >= 4 ? s[..4] : s;
                facts.Children.Add(fact(year(a) + (year(a) == year(b) ? "" : "–" + year(b)), ""));
            }
            if (info.Unread > 0) facts.Children.Add(fact(Num(info.Unread), L("not read yet"), D.Attention));
            if (info.Unreadable > 0)
                facts.Children.Add(fact($"{info.Unreadable}", L("could not be opened"), D.Attention)
                    .Tip(L("Permissions, or a file that vanished while being read. It is tried again if it changes.")));
            if (info.Unrecognised > 0)
                facts.Children.Add(fact(Num(info.Unrecognised), L("not photos or videos the app reads"), D.Attention)
                    .Tip(L($"Left out: {info.UnrecognisedKinds}. PhotoMerge reads JPEG, PNG, GIF, WebP, HEIC/AVIF, TIFF and TIFF-based RAW, and MP4/MOV video. AVI, MKV, WMV and other formats are not included in a clean library.")));
        }

        async void remove()
        {
            if (info.Files > 0 && !await Dialogs.Confirm(L($"Forget {name}?"),
                    L($"The {info.Files} files read from it are forgotten. The folder is not touched."), L("Forget it"), L("Cancel"), destructive: true)) return;
            engine.RemoveSource(info.Id);
            Ui.Invalidate();
        }

        var forget = PlainBtn(Icon("minus.circle", 20, D.Secondary), remove)
            .Tip(L("Forget this source. The folder is not touched."))
            .Disabled(() => engine.Progress.Running);
        Avalonia.Automation.AutomationProperties.SetName(forget, L("Forget this source"));

        var head = HStack(Align.Start, D.Space.M,
            Icon(info.Available ? "folder" : "externaldrive.badge.xmark", 22, info.Available ? D.Accent : D.Attention),
            VStack(Align.Start, 4,
                Text(name, 22, FontWeight.Medium).Truncate(middle: true),
                Text(info.Path, 15, tone: D.Secondary).TruncateHead(),
                info.Available ? null
                    : Text(L("Not found — unplugged or moved. Its files are kept until it is back or removed."), 15, tone: D.Attention).Wrap(),
                facts?.FillW()).Grow(),
            LinkBtn(info.Exclude.Length == 0 ? L("Exclude…") : L($"Exclusions ({LinesOf(info.Exclude).Length})"), () => editing.Value = !editing.Value)
                .Disabled(() => engine.Progress.Running),
            forget).FillW();

        Control editor()
        {
            var draft = new TextBox
            {
                Text = info.Exclude, AcceptsReturn = true, FontSize = 21, Height = 70,
                FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"),
            };
            var row = new List<Control?>();
            foreach (var p in ExclusionPresets)
                row.Add(SmallBtn(p, () =>
                {
                    var lines = LinesOf(draft.Text ?? "");
                    if (!lines.Contains(p)) draft.Text = string.Join("\n", lines.Append(p));
                }));
            row.Add(Spacer());
            row.Add(SmallBtn(L("Cancel"), () => editing.Value = false));
            row.Add(SmallBtn(L("Save"), () => { engine.SetExclusions(info.Id, draft.Text ?? ""); editing.Value = false; }, prominent: true));
            return VStack(Align.Stretch, D.Space.S,
                Divider(),
                Text(L("Leave out — one per line. A name skips that folder or file anywhere inside; a pattern with * matches names or paths."), 15, tone: D.Secondary).Wrap(),
                draft,
                HStack(6, row.ToArray()).FillW(),
                Text(L("Takes effect on the next analysis (Ctrl+R). Files already read that match are forgotten; nothing on disk is touched."), 18, tone: D.Tertiary).Wrap()
            ).Pad(0, D.Space.S, 0, 0);
        }

        return Card(VStack(Align.Stretch, 0, head, If(() => editing.Value, editor)));
    }

    // MARK: - duplicate groups

    private enum GroupsMode { Groups, Review }

    /// Bring `shown` in step with `now`, replacing only the entries that differ, so a
    /// virtualised list keeps its place and rebuilds only the rows that changed.
    private static void Sync<T>(AvaloniaList<T> shown, IReadOnlyList<T> now, Func<T, T, bool> same)
    {
        for (var i = 0; i < now.Count; i++)
        {
            if (i >= shown.Count) shown.Add(now[i]);
            else if (!same(shown[i], now[i])) shown[i] = now[i];
        }
        if (shown.Count > now.Count) shown.RemoveRange(now.Count, shown.Count - now.Count);
    }

    /// Keys for a pane that has nothing to type into: they are taken at the window, as
    /// long as the pane is in it. `handle` says whether the key was used.
    private static void OnWindowKeys(Control owner, Func<KeyEventArgs, bool> handle)
    {
        TopLevel? top = null;
        void onKey(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None || !owner.IsEffectivelyVisible) return;
            if (e.Source is TextBox or ComboBox or ComboBoxItem or Slider) return;
            if (handle(e)) { e.Handled = true; Ui.Invalidate(); }
        }
        owner.AttachedToVisualTree += (_, _) =>
        {
            top = TopLevel.GetTopLevel(owner);
            top?.AddHandler(InputElement.KeyDownEvent, onKey, RoutingStrategies.Tunnel);
        };
        owner.DetachedFromVisualTree += (_, _) => { top?.RemoveHandler(InputElement.KeyDownEvent, onKey); top = null; };
    }

    /// Whether a key pressed at `e.Source` is meant for `pane`: nothing has the focus, or something inside it has.
    private static bool KeyIsFor(Control pane, KeyEventArgs e) =>
        e.Source is TopLevel || (e.Source is Visual v && (ReferenceEquals(v, pane) || pane.IsVisualAncestorOf(v)));

    public static Control GroupsView() =>
        Switch(() => (engine.Groups.Count == 0 && engine.ReviewPairs.Count == 0, engine.Stats.Files), k =>
        {
            if (k.Item1)
                return EmptyState(k.Item2 == 0 ? "questionmark.folder" : "checkmark.seal.fill",
                    k.Item2 == 0 ? L("Nothing analysed yet") : L("No duplicates found"),
                    k.Item2 == 0 ? L("Add a folder and press Analyse.")
                                 : L($"All {k.Item2} files are distinct at the current similarity setting. Widen the radius in Dials to look harder."));

            int undecided() => engine.ReviewPairs.Count(p => !p.Decided);
            var mode = new State<GroupsMode>(undecided() > 0 && engine.Groups.Count == 0 ? GroupsMode.Review : GroupsMode.Groups);
            DevActions["groups-review"] = () => mode.Value = GroupsMode.Review;

            var picker = VStack(Align.Stretch, 0,
                Segments(() => mode.Value, v => mode.Value = v,
                    (GroupsMode.Groups, () => engine.GroupsTotal > engine.Groups.Count
                        ? L($"Groups  {engine.Groups.Count} of {Num(engine.GroupsTotal)}") : L($"Groups  {engine.Groups.Count}")),
                    (GroupsMode.Review, () => undecided() > 0 ? L($"Edited copies  {undecided()}") : L("Edited copies ✓")))
                    .CenterH().Pad(0, D.Space.S),
                Divider()
            ).Visible(() => engine.ReviewPairs.Count > 0);

            var body = Switch(() => mode.Value == GroupsMode.Review && engine.ReviewPairs.Count > 0 ? 0 : engine.Groups.Count == 0 ? 1 : 2, which => which switch
            {
                0 => ReviewList(),
                1 => EmptyState("checkmark.seal.fill", L("No duplicates yet"),
                        L("Nothing was merged automatically. The pairs under Edited copies are ones the app would not decide on its own.")),
                _ => GroupsSplit(),
            });
            return Docked(new[] { picker }, body);
        });

    /// The groups down the left, the chosen one's detail beside them.
    private static Control GroupsSplit()
    {
        var selected = new State<int?>(engine.Groups.FirstOrDefault()?.Id);
        Engine.Group? current() => selected.Value is { } id ? engine.Groups.FirstOrDefault(g => g.Id == id) : null;

        var shown = new AvaloniaList<Engine.Group>();
        List<Engine.Group>? source = null;
        var syncing = false;
        var list = new ListBox
        {
            ItemsSource = shown, SelectionMode = SelectionMode.Single,
            Background = Brushes.Transparent, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            ItemTemplate = new FuncDataTemplate<Engine.Group>((g, _) => g == null ? null : GroupRow(g), supportsRecycling: false),
        };
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(D.Space.M, 5)) },
        });
        list.SelectionChanged += (_, _) =>
        {
            if (!syncing && list.SelectedItem is Engine.Group g) selected.Value = g.Id;
        };
        list.Bind(l =>
        {
            syncing = true;
            try
            {
                if (!ReferenceEquals(source, engine.Groups))
                {
                    source = engine.Groups;
                    Sync(shown, source, (a, b) => a.Signature == b.Signature);
                }
                var want = selected.Value is { } id ? shown.FirstOrDefault(g => g.Id == id) : null;
                if (!ReferenceEquals(l.SelectedItem, want)) l.SelectedItem = want;
            }
            finally { syncing = false; }
        });

        // The detail is rebuilt when the group changes; a change within the same group
        // (a different copy kept) leaves the page where it was.
        ScrollViewer? detailScroll = null; int? detailId = null;
        var detail = Switch(() => current() is { } g ? g.Signature : null, _ =>
        {
            if (current() is not { } g)
            {
                detailScroll = null; detailId = null;
                return EmptyState("sidebar.right", L("Select a group"),
                    L("Each group is one photograph the app believes it has more than one copy of. Open one to see why, and which copy it would keep."));
            }
            var offset = detailId == g.Id && detailScroll != null ? detailScroll.Offset : default;
            var view = GroupDetail(g);
            detailId = g.Id; detailScroll = view;
            if (offset.Y > 0) Dispatcher.UIThread.Post(() => view.Offset = offset, DispatcherPriority.Loaded);
            return view;
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(320, GridUnitType.Pixel) { MinWidth = 280, MaxWidth = 360 });
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star) { MinWidth = 420 });
        var splitter = new GridSplitter { Width = 5, ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        var line = VDivider(); line.IsHitTestVisible = false; line.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(list, 0); Grid.SetColumn(splitter, 1); Grid.SetColumn(line, 1); Grid.SetColumn(detail, 2);
        grid.Children.Add(list); grid.Children.Add(splitter); grid.Children.Add(line); grid.Children.Add(detail);

        DevActions["groups-last"] = () => selected.Value = engine.Groups.LastOrDefault()?.Id;

        // ←/→ (and ↑/↓) move between groups without leaving the keyboard (PLAN §5)
        OnWindowKeys(grid, e =>
        {
            if (!KeyIsFor(grid, e)) return false;
            var step = e.Key is Key.Down or Key.Right ? 1 : e.Key is Key.Up or Key.Left ? -1 : 0;
            if (step == 0 || selected.Value is not { } cur) return false;
            var groups = engine.Groups;
            var i = groups.FindIndex(g => g.Id == cur);
            if (i < 0) return false;
            var next = i + step;
            if (next >= 0 && next < groups.Count)
            {
                selected.Value = groups[next].Id;
                if (next < shown.Count) list.ScrollIntoView(next);
            }
            return true;
        });
        return grid;
    }

    /// The boundary cases: pairs that are clearly one frame but not identical — a
    /// re-grade, a filter, an export with different colour. Whether that is "the same
    /// photograph" is a matter of taste, so the app asks rather than guesses.
    public static Control ReviewList()
    {
        var shown = new AvaloniaList<Engine.ReviewPair>();
        List<Engine.ReviewPair>? source = null;
        // There can be hundreds of pairs: only the cards on screen are built.
        var cards = new ItemsControl
        {
            ItemsSource = shown,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<Engine.ReviewPair>((p, _) => p == null ? null : ReviewCard(p).Pad(0, D.Space.L, 0, 0), supportsRecycling: false),
        };
        cards.Bind(_ =>
        {
            if (ReferenceEquals(source, engine.ReviewPairs)) return;
            source = engine.ReviewPairs;
            Sync(shown, source, (a, b) => a.Equals(b));
        });
        return Scroll(VStack(Align.Stretch, 0,
            Text(L("Pairs that may be one photo: an edit, another format, or a frame of a burst. The app never merges these on its own — say for each."), 18, tone: D.Secondary)
                .Wrap().MaxW(640).Left(),
            Text(L("For video clips the app compares only three frames: play both before you say."), 18, tone: D.Secondary)
                .Wrap().MaxW(640).Left().Pad(0, D.Space.L, 0, 0)
                .Visible(() => engine.ReviewPairs.Any(p => p.IsVideo)),
            cards
        ).Pad(20));
    }

    /// Swift's `String(format:)` for a sentence written that way: its key keeps the
    /// printf holes ("%.1f") the Mac's table is keyed by, filled here in order.
    private static string CFormat(string format, params double[] values)
    {
        var i = 0;
        return System.Text.RegularExpressions.Regex.Replace(format, @"%\.(\d)f", m =>
            i < values.Length ? values[i++].ToString("F" + m.Groups[1].Value, CultureInfo.InvariantCulture) : m.Value);
    }

    public static Control ReviewCard(Engine.ReviewPair pair)
    {
        var same = pair.Outcome == Clusterer.Pair.Outcome.YouSame;

        // The copy "same photograph" would keep, by the cascade's own order: most pixels,
        // the one that names its camera, a first-hand format, then the larger file.
        Engine.ReviewPair.Side keeps()
        {
            var a = pair.A; var b = pair.B;
            if ((long)a.W * a.H != (long)b.W * b.H) return (long)a.W * a.H > (long)b.W * b.H ? a : b;
            if (!pair.IsVideo)
            {
                if (a.HasCamera != b.HasCamera) return a.HasCamera ? a : b;
                if (a.FirstHand != b.FirstHand) return a.FirstHand ? a : b;
            }
            return a.Bytes >= b.Bytes ? a : b;
        }

        string explanation()
        {
            if (pair.IsVideo)
                return pair.Decided ? L("You decided this pair.")
                    : L("The same length, and the three frames sampled from each agree. That is what one recording saved twice looks like — and also what two takes from a fixed camera look like.");
            if (pair.MaeHi is not { } hi || pair.MaeLo is not { } lo) return L("You decided this pair by hand.");
            if (hi - lo > Clusterer.MaxSlope)
                return L("Taken in the same second and nearly alike, but the fine detail differs. That is what two frames of a burst look like — and also one shot saved in another format. Look at both, then say.");
            return CFormat(L("Taken at the same instant, and they differ evenly across the frame — %.1f on a 0–255 scale in the fine detail, %.1f in the broad shapes — the way an edit, a filter or a crop does. Two different photographs would differ more in the detail than in the shapes; two saves of one photograph would differ by under %.0f."),
                           hi, lo, Clusterer.ConfirmMAE);
        }

        Control side(Engine.ReviewPair.Side s)
        {
            var picture = new Panel { Width = 180, Height = 180 };
            picture.Children.Add(Thumb(s.Path, 180));
            if ((!pair.Decided || same) && s.Id == keeps().Id)
                picture.Children.Add(Box(Badge(pair.Decided ? L("KEPT") : L("WOULD KEEP"), D.Keep), D.Surface, radius: 99).Left().Top().Pad(6));
            var facts = $"{s.W}×{s.H} · {ByteString(s.Bytes)}" + (s.Seconds is { } sec ? Fmt.F($" · {sec:0.0} s") : "");
            return VStack(Align.Start, 4,
                picture,
                Text(Paths.FileName(s.Path), 20, FontWeight.Medium).Truncate(middle: true).W(180),
                Text(facts, 18, tone: D.Secondary),
                s.CapturedAt is { } t ? Text(Pretty(t), 18, tone: D.Tertiary) : null,
                HStack(D.Space.M,
                    s.Seconds != null ? LinkBtn(L("Play"), () => Platform.Open(s.Path), 18).Tip(L("Opens the clip in your video player")) : null,
                    LinkBtn(L("Show in File Explorer"), () => Platform.Reveal(s.Path), 18)));
        }

        var actions = pair.Decided
            ? VStack(Align.Start, D.Space.S,
                IconLabel(same ? (pair.IsVideo ? L("You said: the same recording") : L("You said: the same photograph"))
                               : (pair.IsVideo ? L("You said: different recordings") : L("You said: different photographs")),
                          "checkmark.circle.fill", 18, D.Keep, FontWeight.Medium),
                Btn(L("Undo"), () => engine.Decide(pair, null)))
            : VStack(Align.Start, D.Space.S,
                Btn(pair.IsVideo ? L("Same recording — keep one") : L("Same photograph — keep one"), () => engine.Decide(pair, true), prominent: true, icon: "square.on.square"),
                Btn(L("Different — keep both"), () => engine.Decide(pair, false), icon: "square.split.2x1"));

        // Photos on the left, the question on the right: stacked, a card was taller
        // than the list at the default window size and its buttons sat out of sight.
        return Card(HStack(Align.Start, D.Space.L,
            side(pair.A),
            side(pair.B),
            VStack(Align.Stretch, D.Space.M,
                Text(explanation(), 15, tone: D.Secondary).Wrap(),
                actions.Disabled(() => engine.Progress.Running)).Grow()).FillW());
    }

    private static string MethodLabel(string method) => method switch
    {
        "exact" => L("IDENTICAL"),
        "same image" => L("RE-ENCODED"),
        "same recording" => L("VIDEO"),
        "chosen" => L("YOUR CALL"),
        _ => L("SIMILAR"),
    };

    private static string MethodHelp(string method) => method switch
    {
        "exact" => L("Every byte the same."),
        "same image" => L("The same pixels, saved in another file format or with other metadata."),
        "same recording" => L("The same video in every file."),
        "chosen" => L("You said these are one photo."),
        _ => L("The same picture, resized or re-compressed; checked pixel by pixel and by when it was taken."),
    };

    public static Control GroupRow(Engine.Group group) =>
        HStack(D.Space.M,
            Thumb(group.Files.FirstOrDefault()?.Path ?? "", 46),
            VStack(Align.Start, 3,
                HStack(D.Space.S,
                    Text(L($"{group.Size} copies"), 22, FontWeight.Medium),
                    Badge(MethodLabel(group.Method), D.Secondary).Tip(MethodHelp(group.Method))),
                HStack(D.Space.S,
                    Text(ByteString(group.Wasted), 15, FontWeight.Medium, D.Attention),
                    // a file's own date is when it was copied, not taken: said so
                    group.LocalTime is { } t
                        ? Text(group.TimeSource?.StartsWith("mtime", StringComparison.Ordinal) == true ? L($"file date {Pretty(t)}") : Pretty(t), 15, tone: D.Secondary).Truncate().Grow()
                        : null).FillW()).Grow()
        ).Pad(0, 3);

    public static ScrollViewer GroupDetail(Engine.Group group)
    {
        // Too narrow for a copy's button beside it (the advanced pane, a small window).
        var narrow = new State<bool>(false);

        // "2 copies of one photograph" misled when the extra was not a photograph
        // at all but a second copy of the Live Photo's clip, as Photos sometimes keeps.
        string headline()
        {
            var dups = group.Files.Where(f => f.Role == "duplicate").ToList();
            var clips = dups.Count(f => f.IsClip);
            if (clips > 0 && clips == dups.Count)
                return L($"One photograph, with {(clips == 1 ? L("an extra copy") : L($"{clips} extra copies"))} of its Live Photo clip");
            return group.Method == "same recording" ? L($"{group.Size} copies of one recording") : L($"{group.Size} copies of one photograph");
        }

        // Everything that stays — the photo and, for a Live Photo, its clip — and
        // everything left out. Shown apart, so the clip does not look discarded.
        var kept = group.Files.Where(f => f.Role == "canonical").Concat(group.Files.Where(f => f.Role == "companion")).ToList();
        var leftOut = group.Files.Where(f => f.Role == "duplicate").ToList();
        var leftOutIds = leftOut.Select(f => f.Id).ToHashSet();
        // The extras Tidy will move: never one in a Photos library, or one holding what
        // its kept copy lacks.
        List<Tidy.Candidate> trashable() => engine.TidyPlan.Candidates.Where(c => leftOutIds.Contains(c.FileID)).ToList();
        var clip = group.Files.FirstOrDefault(f => f.Role == "companion");

        // The copies a person can choose between, in a fixed order: the number beside
        // each is its key, and it stays with that copy whichever is kept.
        var choosable = group.Files.Where(f => !f.IsClip).OrderBy(f => f.Id).ToList();
        int? number(Engine.FileRow f)
        {
            if (f.IsClip || choosable.Count <= 1) return null;
            var i = choosable.FindIndex(x => x.Id == f.Id);
            return i < 0 || i >= 9 ? null : i + 1;
        }

        string summary()
        {
            var k = clip == null ? L("Keeping 1 file.") : L("Keeping 2 files — the photo and its Live Photo clip.");
            var n = leftOut.Count;
            var o = n == 1 ? L($"Leaving out 1 extra copy ({ByteString(group.Wasted)}).")
                           : L($"Leaving out {n} extra copies ({ByteString(group.Wasted)}).");
            return k + L(" ") + o;
        }

        // Choosing a copy that is not the Live Photo's still keeps the clip only as a
        // video of its own: Photos pairs the two by an identifier only the still carries.
        async void choose(Engine.FileRow f)
        {
            if (f.Role == "canonical" || f.IsClip) return;
            if (clip?.ContentID is { } cid && group.Files.FirstOrDefault(x => x.Role == "canonical")?.ContentID == cid && f.ContentID != cid)
            {
                // A choice that would leave the Live Photo behind waits for a yes.
                if (!await Dialogs.Confirm(L("This copy is not the Live Photo"),
                        L("Its motion clip will be kept as a separate video, so the photo will no longer move in Photos."),
                        L("Keep this one anyway"), L("Cancel"))) return;
            }
            engine.Keep(f.Id, group);
            Ui.Invalidate();
        }

        void compare() => _ = Dialogs.Sheet(L("Compare"), close => CompareView(choosable, close), width: 1040, height: 720, resizable: true);

        // This group's extras, now: to the Recycle Bin, Ctrl+Z puts them back.
        Control trashButton() =>
            Btn(() => trashable().Count == leftOut.Count ? L("Move this group's extras to the Recycle Bin")
                                                         : L($"Move {trashable().Count} of them to the Recycle Bin"),
                () => engine.TidyNow(trashable().Select(c => c.FileID).ToHashSet()), icon: "trash")
                .Disabled(() => engine.Progress.Running)
                .Tip(L("The copy being kept stays where it is. Ctrl+Z or the Recycle Bin puts them back."))
                .Visible(() => trashable().Count > 0);

        Control content(bool isNarrow)
        {
            // everything kept, in one green-edged box
            var keptRows = VStack(Align.Stretch, 0, kept.Select(f => (Control?)CopyRow(f, group, number(f), choose, isNarrow)).ToArray());
            var keptBox = new Panel
            {
                Children =
                {
                    new Border { CornerRadius = new CornerRadius(D.Radius.Card), Opacity = 0.43, [!Border.BackgroundProperty] = D.Res(D.KeepSoft) },
                    keptRows,
                    new Border
                    {
                        CornerRadius = new CornerRadius(D.Radius.Card), IsHitTestVisible = false, BorderThickness = new Thickness(1), Opacity = 0.45,
                        [!Border.BorderBrushProperty] = D.Res(D.Keep),
                    },
                },
            }.FillW();

            Control? leftOutSection = null;
            if (leftOut.Count > 0)
            {
                var label = SectionLabel(L($"Left out · {ByteString(group.Wasted)}"));
                // narrow: the button under the heading, not squeezed beside it
                Control header = isNarrow
                    ? VStack(Align.Start, D.Space.S, label, trashButton())
                    : HStack(0, label, Spacer(), trashButton()).FillW();
                // not while a rescan is under way: what was just moved is not counted yet
                var note = Text(() => trashable().Count == 0
                        ? L("These stay where they are: each is in your Photos library, or holds a date, a place or a camera name the kept copy lacks. Saving a clean library carries that over.")
                        : L("The others stay where they are: each is in your Photos library, or holds a date, a place or a camera name the kept copy lacks."),
                    15, tone: D.Secondary).Wrap()
                    .Visible(() => trashable().Count < leftOut.Count && !engine.Progress.Running);
                var rows = VStack(Align.Stretch, D.Space.S, leftOut.Select(f =>
                {
                    var outline = new Border
                    {
                        CornerRadius = new CornerRadius(D.Radius.Card), IsHitTestVisible = false, BorderThickness = new Thickness(0.5),
                        [!Border.BorderBrushProperty] = D.Res(D.Quaternary),
                    };
                    return (Control?)new Panel { Children = { CopyRow(f, group, number(f), choose, isNarrow), outline } }.FillW();
                }).ToArray());
                leftOutSection = VStack(Align.Stretch, D.Space.L, header, note, rows);
            }

            return VStack(Align.Stretch, D.Space.L,
                // headline
                VStack(Align.Start, D.Space.Xs, Text(headline(), 28, FontWeight.SemiBold).Wrap(), Text(summary(), 18, tone: D.Secondary).Wrap()),

                // the copies first: choosing one is what this screen is for
                HStack(0, SectionLabel(L("Kept")), Spacer(),
                    choosable.Count > 1
                        ? Btn(L("Compare"), compare, icon: "rectangle.split.2x1")
                            .Tip(L("Side by side at the same size, or flip between them (space)"))
                        : null).FillW(),
                keptBox,
                leftOutSection,
                choosable.Count > 1
                    ? TipBanner("keep-keys", "keyboard", L("Press 1–9 to keep a different copy, or space to compare them side by side."))
                    : null,

                // what the resolver decided, and on what evidence
                Card(VStack(Align.Stretch, D.Space.S,
                    HStack(0, SectionLabel(L("What this photograph is")), Spacer(), LinkBtn(L("Why?"), () => engine.Inspect(group.Id))).FillW(),
                    FactRow(L("When"),
                        group.LocalTime is { } t ? Pretty(t) + (group.UtcOffset is { } o ? $" ({o})" : "") : L("unknown"),
                        string.Join(" · ", new[] { group.TimeSource, group.ZoneSource }.Where(s => s != null && s != "none"))),
                    FactRow(L("Where"),
                        group.Lat is { } lat ? PlaceLabel(lat, group.Lon ?? 0) : L("unknown"),
                        group.PlaceSource == "none" ? "" : group.PlaceSource ?? "")))
            ).Pad(20);
        }

        var view = Scroll(Switch(() => narrow.Value, content));
        // the width offered, not the width taken: a wide layout must not hold
        // itself in place by pushing the pane wider
        view.SizeChanged += (_, e) => narrow.Value = e.NewSize.Width < 640;
        DevActions["groups-compare"] = () => { if (TopLevel.GetTopLevel(view) is Window w) w.Content = CompareView(choosable, () => { }); };

        // keyboard-first (PLAN §5): 1–9 keeps that copy, space compares
        OnWindowKeys(view, e =>
        {
            if (!(KeyIsFor(view, e) || e.Source is ListBox or ListBoxItem)) return false;
            if (e.Key == Key.Space)
            {
                if (e.Source is Button) return false;   // the button under the focus is what space presses
                if (choosable.Count > 1) compare();
                return true;
            }
            var n = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 + 1
                  : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 + 1 : 0;
            if (n < 1 || n > Math.Min(9, choosable.Count) || choosable.Count <= 1) return false;
            // the key of the copy already kept changes nothing: it used to withdraw a
            // choice the person had made
            choose(choosable[n - 1]);
            return true;
        });
        return view;
    }

    /// Two copies at the same size, side by side — or flipped in one frame, which is
    /// how a difference in crop, colour or sharpness actually becomes visible.
    public static Control CompareView(List<Engine.FileRow> files, Action dismiss)
    {
        if (files.Count == 0) return Btn(L("Done"), dismiss).Pad(20);
        var a = new State<int>(0);
        var b = new State<int>(Math.Min(1, files.Count - 1));
        var flipped = new State<bool>(false);
        var showB = new State<bool>(false);

        Control pane(State<int> slot)
        {
            var i = Math.Clamp(slot.Value, 0, files.Count - 1);
            var f = files[i];
            Control name;
            if (files.Count > 2)
            {
                var box = new ComboBox
                {
                    ItemsSource = files.Select((x, n) => $"{n + 1}. {Paths.FileName(x.Path)}").ToList(),
                    SelectedIndex = i, FontSize = 18, MaxWidth = 260, VerticalAlignment = VerticalAlignment.Center,
                };
                box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) slot.Value = box.SelectedIndex; };
                name = box;
            }
            else name = Text(Paths.FileName(f.Path), 21, FontWeight.Medium).Truncate(middle: true);

            var facts = Text($"{f.W}×{f.H} · {ByteString(f.Bytes)} · {Paths.Ext(f.Path).ToUpperInvariant()}", 15, tone: D.Secondary);
            var caption = new DockPanel { LastChildFill = false, Margin = new Thickness(0, D.Space.S, 0, 0) };
            void dock(Control c, Dock where) { DockPanel.SetDock(c, where); caption.Children.Add(c); }
            facts.Margin = new Thickness(D.Space.S, 0, 0, 0);
            dock(facts, Dock.Right);
            dock(name, Dock.Left);
            if (f.Role == "canonical")
            {
                var keep = Badge(L("KEEP"), D.Keep);
                keep.Margin = new Thickness(D.Space.S, 0, 0, 0); keep.VerticalAlignment = VerticalAlignment.Center;
                dock(keep, Dock.Left);
            }
            return Docked(Array.Empty<Control>(), LargeImage(f.Path), caption);
        }

        var header = HStack(D.Space.S,
            Segments(() => flipped.Value, v => flipped.Value = v, (false, L("Side by side")), (true, L("Flip"))),
            Text(L("Space or ←/→ flips between them"), 15, tone: D.Secondary).Visible(() => flipped.Value),
            Spacer(),
            Btn(L("Done"), dismiss)).FillW();
        header.Margin = new Thickness(0, 0, 0, D.Space.M);

        var body = Switch(() => (flipped.Value, a.Value, b.Value, showB.Value), k =>
        {
            if (k.Item1) return pane(k.Item4 ? b : a);
            var two = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            var left = pane(a); var right = pane(b);
            left.Margin = new Thickness(0, 0, D.Space.M / 2, 0); right.Margin = new Thickness(D.Space.M / 2, 0, 0, 0);
            Grid.SetColumn(right, 1);
            two.Children.Add(left); two.Children.Add(right);
            return two;
        });

        var root = Docked(new Control[] { header }, body);
        root.Margin = new Thickness(20);
        root.MinWidth = 860; root.MinHeight = 580;
        OnWindowKeys(root, e =>
        {
            switch (e.Key)
            {
                case Key.Space: showB.Value = !showB.Value; return true;
                case Key.Left: showB.Value = false; return true;
                case Key.Right: showB.Value = true; return true;
                default: return false;
            }
        });
        return root;
    }

    /// A full-size image, fitted. Decoded at up to 1800 px so detail is comparable.
    public static Control LargeImage(string path) => new LargeImageHost(path);

    /// Gives the picture whatever room the layout has for it: the picture itself is a
    /// fixed-size control, so it is resized to the room each time that changes.
    private sealed class LargeImageHost : Decorator
    {
        public LargeImageHost(string path)
        {
            ClipToBounds = true;
            // built large, so it is decoded with detail to spare; sized to the room in Measure
            Child = new ThumbControl(path, 1200, D.Radius.Card, fit: true, height: 1200);
        }

        protected override Size MeasureOverride(Size available)
        {
            if (Child is { } c && !double.IsInfinity(available.Width) && !double.IsInfinity(available.Height)
                && available.Width >= 1 && available.Height >= 1)
            {
                if (Math.Abs(c.Width - available.Width) > 0.5) c.Width = available.Width;
                if (Math.Abs(c.Height - available.Height) > 0.5) c.Height = available.Height;
                c.Measure(available);
            }
            return default;   // takes what it is given, asks for nothing
        }

        protected override Size ArrangeOverride(Size final)
        {
            Child?.Arrange(new Rect(final));
            return final;
        }
    }

    public static Control FactRow(string label, string value, string source) =>
        HStack(D.Space.S,
            Text(label, 15, FontWeight.SemiBold, D.Secondary).W(66),
            Text(value, 22).Wrap().Grow(),
            source.Length == 0 ? null : SourcePill(source, IsInferred(source))).FillW();

    /// One copy of a group. `number` is its key (1–9); `choose` keeps it instead;
    /// `narrow`: too narrow for the button at the right, so it goes under the text.
    public static Control CopyRow(Engine.FileRow file, Engine.Group? group = null, int? number = null,
                                  Action<Engine.FileRow>? choose = null, bool narrow = false)
    {
        var chosenByYou = file.Reason == "kept: you chose this copy";

        Control size() => HStack(D.Space.S,
            Text($"{file.W} × {file.H}", 15, tone: D.Secondary),
            Text(ByteString(file.Bytes), 15, tone: D.Secondary));

        Control? keepButton() =>
            file.Role == "duplicate" && !file.IsClip && choose != null
                ? Btn(L("Keep this one instead"), () => choose(file)).Disabled(() => engine.Progress.Running)
                : null;

        // What this file is, in a line.
        var detail = file.Role == "companion" ? L("Saved with the photo above, as one Live Photo")
                   : file.IsClip ? L("Another copy of the same clip — nothing to choose")
                   : file.Reason is { } r ? Ldyn(r) : null;

        var badges = new List<Control?>();
        if (file.Role == "canonical") badges.Add(Badge(chosenByYou ? L("KEEP · YOUR CHOICE") : L("KEEP"), D.Keep));
        else if (file.Role == "companion") { badges.Add(Badge(L("KEEP"), D.Keep)); badges.Add(Badge(L("LIVE PHOTO CLIP"), D.Accent)); }
        else if (file.IsClip) badges.Add(Badge(L("EXTRA CLIP"), D.Secondary));
        else badges.Add(Badge(L("DUPLICATE"), D.Secondary));
        if (!narrow) badges.Add(size());

        var show = PlainBtn(IconLabel(L("Show in File Explorer"), "arrow.up.forward.app", 15, D.Accent), () => Platform.Reveal(file.Path));
        show.Classes.Add("link");

        Control? numberBox = null;
        if (number is { } n)
        {
            var digit = Text($"{n}", 18, FontWeight.SemiBold, D.Tertiary);
            digit.HorizontalAlignment = HorizontalAlignment.Center;
            numberBox = Box(digit, D.Track, radius: 4).W(22).H(22).Tip(L($"Press {n} to keep this copy"));
        }

        return HStack(Align.Center, D.Space.M,
            Thumb(file.Path, 104),
            VStack(Align.Start, D.Space.Xs,
                HStack(D.Space.S, badges.ToArray()),
                narrow ? size() : null,   // its own line: beside the badge it was too wide
                Text(Paths.FileName(file.Path), 21, FontWeight.Medium).Truncate(middle: true).Selectable(),
                Text(Paths.Dir(file.Path), 18, tone: D.Tertiary).TruncateHead(),
                detail != null ? Text(detail, 15, tone: D.Secondary).Wrap() : null,
                HStack(D.Space.M,
                    show,
                    group != null && file.Role == "canonical" && chosenByYou
                        ? LinkBtn(L("Let the app choose"), () => engine.Keep(null, group)).Disabled(() => engine.Progress.Running) : null
                ).Pad(0, 1, 0, 0),
                narrow ? keepButton()?.Pad(0, D.Space.Xs, 0, 0) : null).Grow(),
            narrow ? null : keepButton(),
            numberBox).FillW().Pad(D.Space.M);
    }
}
