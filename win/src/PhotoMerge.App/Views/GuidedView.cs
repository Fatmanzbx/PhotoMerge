using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

/// The default window: one flow, four steps across the top. Add photos →
/// Duplicates → Time & place → Save. Duplicates and Time & place can be taken in
/// either order and revisited as often as needed. Save opens as soon as photos are
/// read: a date and a place for every photo is welcome, never required (the owner's
/// call, Dec 2026 — people come to remove duplicates).
/// Every pane is also under View → Advanced Tools.
public static partial class Views
{
    /// A pane between a fixed top and a fixed bottom, the middle taking the rest.
    internal static Control Docked(Control?[] top, Control middle, params Control?[] bottom)
    {
        var d = new DockPanel();
        foreach (var t in top) if (t != null) { DockPanel.SetDock(t, Avalonia.Controls.Dock.Top); d.Children.Add(t); }
        foreach (var b in bottom.Reverse()) if (b != null) { DockPanel.SetDock(b, Avalonia.Controls.Dock.Bottom); d.Children.Add(b); }
        d.Children.Add(middle);
        return d;
    }

    /// A scrolling page: its content at most `maxWidth` wide, centred, with a margin.
    internal static Control Page(double maxWidth, Control content)
    {
        content.MaxWidth = maxWidth;
        content.Margin = new Thickness(24);
        content.HorizontalAlignment = HorizontalAlignment.Stretch;
        return Scroll(content);
    }

    public static Control GuidedView() =>
        Docked(new[] { StepBar(), Divider() },
             Switch(() => engine.Step, s => s switch
             {
                 Guide.Step.Add => AddStep(),
                 Guide.Step.Duplicates => DuplicatesStep(),
                 Guide.Step.Places => PlacesStep(),
                 _ => SaveStep(),
             }).On(D.Canvas),
             Divider(), StatusBar());

    // MARK: - step bar

    private static bool StepDone(Guide.Step s) => s switch
    {
        Guide.Step.Add => engine.Stats.Assets > 0,
        Guide.Step.Duplicates => engine.Stats.Assets > 0 && engine.UndecidedEdits == 0,
        Guide.Step.Places => engine.Stats.Assets > 0 && engine.MissingSettled && engine.Audit.Count == 0 && engine.Ballots.Count == 0,
        // done once something is saved, or every extra copy is in the Recycle Bin —
        // one group's button alone does not finish the step
        _ => engine.WrittenCount > 0 || (engine.Tidied > 0 && engine.TidyPlan.Candidates.Count == 0),
    };

    private static bool StepReachable(Guide.Step s) => s switch
    {
        Guide.Step.Add => true,
        Guide.Step.Save => engine.Stats.Assets > 0,
        _ => engine.Stats.Assets > 0,
    };

    /// What still needs the person on that step.
    private static int StepPending(Guide.Step s)
    {
        if (engine.Stats.Assets == 0) return 0;
        return s switch
        {
            Guide.Step.Duplicates => engine.UndecidedEdits,
            // the same number as the "Worked out for you" tab: questions only the person
            // can answer. Photos without a date or place are the heading's number, and
            // optional, so they do not make the step look unfinished.
            Guide.Step.Places => engine.PlaceQuestions,
            _ => 0,
        };
    }

    public static Control StepBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var s in Guide.StepAllCases)
        {
            if (s != Guide.Step.Add)
            {
                var prev = (Guide.Step)((int)s - 1);
                row.Children.Add(new Border { Height = 3, Width = 56, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center }
                    .Bind(b => b[!Border.BackgroundProperty] = D.Res(StepDone(prev) ? D.KeepSoft : D.Track)));
            }
            var disc = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15) };
            var mark = Switch(() => StepDone(s) && engine.Step != s, check => check
                ? Icon("checkmark", 16, D.OnAccent, 3)
                : new TextBlock { Text = $"{(int)s + 1}", FontSize = 15, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    .Bind(t => t[!TextBlock.ForegroundProperty] = D.Res(engine.Step == s ? D.OnAccent : D.Secondary)));
            mark.HorizontalAlignment = HorizontalAlignment.Center; mark.VerticalAlignment = VerticalAlignment.Center;
            disc.Child = mark;
            disc.Bind(d =>
            {
                var current = engine.Step == s;
                d[!Border.BackgroundProperty] = D.Res(current ? D.Accent : StepDone(s) ? D.Keep : D.Surface);
                d.BorderThickness = new Thickness(current || StepDone(s) ? 0 : 1);
                d[!Border.BorderBrushProperty] = D.Res(D.Hairline);
            });
            var title = new TextBlock { Text = s.Title(), FontSize = 19, VerticalAlignment = VerticalAlignment.Center }.Bind(t =>
            {
                var current = engine.Step == s;
                t.FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal;
                t[!TextBlock.ForegroundProperty] = D.Res(current ? D.Primary : D.Secondary);
            });
            var badge = Badge(() => Num(StepPending(s)), D.Attention).Visible(() => StepPending(s) > 0);
            var pill = Box(HStack(10, disc, title, badge), radius: 99, pad: new Thickness(14, 8));
            pill.Bind(p => { if (engine.Step == s) p[!Border.BackgroundProperty] = D.Res(D.AccentSoft); else p.Background = Brushes.Transparent; });
            row.Children.Add(PlainBtn(pill, () => engine.Step = s)
                .Enabled(() => StepReachable(s))
                .Tip(() => s != Guide.Step.Add && !StepReachable(s) ? L("Add photos first.") : null));
        }
        // beside the steps, never over them: at a narrow window it covered "Save"
        var all = PlainBtn(IconLabel(L("All panes"), "sidebar.left", 15), () => engine.Advanced = true)
            .Tip(L("Every pane and setting, with a sidebar (Ctrl+Alt+A). The same app, nothing tucked away."));
        all.Margin = new Thickness(0, 0, D.Space.L, 0);
        var steps = new Border { Child = row, Padding = new Thickness(0, D.Space.M) }.Grow();
        return HStack(0, steps, all).FillW().On(D.Bar);
    }

    /// The bar along the bottom of a step: where things stand, and the way on.
    public static Control StepFooter(Func<string?> note, params Control?[] actions)
    {
        var n = Text(() => note() ?? "", 18, tone: D.Secondary).Lines(2);
        n.VerticalAlignment = VerticalAlignment.Center;
        var row = new FooterRow { Spacing = D.Space.M };
        row.Children.Add(n);
        foreach (var a in actions) if (a != null)
        {
            a.VerticalAlignment = VerticalAlignment.Center;
            // a label that has to give way is cut short with "…", as SwiftUI does
            foreach (var t in a.GetLogicalDescendants().OfType<TextBlock>()) t.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(a);
        }
        return VStack(Align.Stretch, 0, Divider(), row.FillW().On(D.Bar, new Thickness(24, D.Space.M)));
    }

    /// A step's title and one or two lines under it.
    public static Control StepHeading(Func<string> title, Func<string> detail) =>
        VStack(Align.Start, D.Space.Xs,
            Text(title, 33, FontWeight.SemiBold).Wrap(),
            Text(detail, 18, tone: D.Secondary).Wrap());

    // MARK: - 1. add

    public static Control AddStep()
    {
        var targeted = new State<bool>(false);

        // Folders that could not be found, files that could not be opened.
        IEnumerable<Guide.Card> troubles() => engine.OpenCards.Where(c => c.KindValue is Guide.Card.Kind.Unavailable or Guide.Card.Kind.Unreadable);

        async void pick()
        {
            var folders = await Dialogs.PickFolders(L("Choose folders to tidy. They are only read; nothing changes until you choose how to save."), multiple: true);
            if (folders.Count == 0) return;
            foreach (var f in folders) engine.AddSource(f);
            engine.Analyse();
        }

        var dropIcon = Switch(() => targeted.Value, on => Icon("photo.on.rectangle.angled", 54, on ? D.Accent : D.Secondary, 1.2));
        var zone = new Border
        {
            MinHeight = 190, CornerRadius = new CornerRadius(D.Radius.Card),
            Child = VStack(D.Space.M,
                dropIcon,
                Text(() => targeted.Value ? L("Drop to add") : L("Drag folders here"), 26, FontWeight.Medium),
                Btn(L("Choose folders…"), pick).Disabled(() => engine.Progress.Running)).Center(),
        };
        var dash = new Rectangle { RadiusX = D.Radius.Card, RadiusY = D.Radius.Card, StrokeThickness = 1.5, StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 5, 4 }, IsHitTestVisible = false };
        zone.Bind(z =>
        {
            z[!Border.BackgroundProperty] = D.Res(targeted.Value ? D.AccentSoft : D.Surface);
            dash[!Shape.StrokeProperty] = D.Res(targeted.Value ? D.Accent : D.Quaternary);
        });
        DragDrop.SetAllowDrop(zone, true);
        zone.AddHandler(DragDrop.DragEnterEvent, (_, e) => { targeted.Value = true; e.DragEffects = DragDropEffects.Copy; });
        zone.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = DragDropEffects.Copy; });
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => targeted.Value = false);
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            targeted.Value = false;
            var dirs = (e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>())
                .Select(f => f.TryGetLocalPath()).Where(p => p != null && Directory.Exists(p)).Select(p => p!).ToList();
            if (dirs.Count == 0 || engine.Progress.Running) return;
            foreach (var d in dirs) engine.AddSource(d);
            engine.Analyse();
            Ui.Invalidate();
        });
        var dropZone = new Panel { Children = { zone, dash } }.FillW();

        var noDecoder = Engine.HasVideoDecoder ? null : Card(HStack(Align.Start, D.Space.M,
            Icon("exclamationmark.triangle", 30, D.Attention),
            VStack(Align.Start, 4,
                Text(L("Videos can only be matched when their files are identical"), 22, FontWeight.SemiBold).Wrap(),
                Text(L("The video reader (ffmpeg) that ships with PhotoMerge is missing from its folder, so a re-encoded copy of a video will not be recognised as a duplicate. Photos are not affected. Reinstalling PhotoMerge puts it back."), 18, tone: D.Secondary).Wrap()).Grow()).FillW());

        string? footerNote()
        {
            var s = engine.Stats;
            if (engine.Progress.Running) return L("Reading — results fill in as it goes; you can go on to the next step meanwhile.");
            if (s.Assets == 0) return engine.Sources.Count == 0 ? null : L("Nothing read yet.");
            return L($"{Num(s.Assets)} photo{(s.Assets == 1 ? "" : "s")} in {Num(s.Files)} file{(s.Files == 1 ? "" : "s")}")
                + (s.Duplicates > 0 ? L($" · {Num(s.Duplicates)} duplicate cop{(s.Duplicates == 1 ? "y" : "ies")}") : "");
        }

        var page = VStack(Align.Stretch, D.Space.L,
            StepHeading(() => L("Add the photos you want to tidy"),
                        () => L("Folders, drives, a Google Takeout, a phone backup — as many as you like. PhotoMerge only reads them; nothing is changed until you save, and everything can be undone.")),
            dropZone,
            noDecoder,
            ForEach(troubles, c => c.Id + "|" + c.Signature, TroubleCard),
            SectionLabel(L("Added")).Left().Visible(() => engine.SourceInfos.Count > 0),
            ForEach(() => engine.SourceInfos, i => i.Id, SourceCard));

        return Docked(Array.Empty<Control>(), Page(1100, page),
            StepFooter(footerNote,
                // Reading starts when a folder is added; a folder added but never read
                // (added in Advanced, or reading stopped) needs a way to start it here.
                Btn(() => engine.Stats.Files == 0 ? L("Read them") : L("Read the rest"), () => engine.Analyse(), prominent: true, icon: "sparkle.magnifyingglass")
                    .Visible(() => engine.Sources.Count > 0 && !engine.Progress.Running
                                   && (engine.Stats.Files == 0 || engine.SourceInfos.Any(i => i.Unread > 0))),
                Btn(L("Continue to Duplicates"), () => engine.Step = Guide.Step.Duplicates, prominent: true, icon: "arrow.right")
                    .Visible(() => engine.Stats.Assets > 0).Disabled(() => engine.Progress.Running)));
    }

    /// A folder that cannot be found, or files that would not open.
    public static Control TroubleCard(Guide.Card card) =>
        Card(HStack(Align.Start, D.Space.M,
            Icon(card.KindValue == Guide.Card.Kind.Unavailable ? "externaldrive.badge.xmark" : "exclamationmark.triangle", 32,
                 card.KindValue == Guide.Card.Kind.Unavailable ? D.Attention : D.Secondary),
            VStack(Align.Start, 6,
                Text(card.Title, 26, FontWeight.SemiBold).Wrap(),
                Text(card.Detail, 18, tone: D.Secondary).Wrap()).Grow(),
            Btn(L("OK"), () => engine.Acknowledge(card))).FillW());

    // MARK: - 2. duplicates

    // A fresh analysis starts the step afresh — recognised by the files read, not
    // the photographs found: a "same photograph" verdict changes the latter, and
    // used to throw away the tab, the selection and the scroll position (audit R19).
    public static Control DuplicatesStep() => Switch(() => engine.Stats.Files, _ =>
    {
        var showSetting = new State<bool>(false);

        string title()
        {
            var s = engine.Stats;
            if (s.Duplicates > 0)
            {
                // the photos count is the Groups tab's own number, so the two agree
                var g = Math.Max(engine.GroupsTotal, engine.Groups.Count);
                return L($"{Num(s.Duplicates)} extra cop{(s.Duplicates == 1 ? "y" : "ies")} of {Num(g)} photo{(g == 1 ? "" : "s")} · {ByteString(s.WastedBytes)} to free");
            }
            return engine.Progress.Running ? L("Looking for duplicates…") : L("No duplicate copies found");
        }
        // Kept to two lines: at the default window size a longer heading left no room
        // for a single review card. The keep rule is in each group, and in Help.
        string detail() =>
            L("Each photo keeps its best copy and gathers its date, time zone and place from all its copies. Nothing is removed until you save, or move extras to the Recycle Bin.");
        string? footerNote()
        {
            var n = engine.UndecidedEdits;
            if (n > 0) return L($"{n} pair{(n == 1 ? "" : "s")} need{(n == 1 ? "s" : "")} your say: the same photo, or two?");
            if (engine.Stats.Duplicates > 0) return L("Extra copies are left out of a clean library, or moved to the Recycle Bin by Tidy.");
            return null;
        }

        // What the Recycle Bin button will and will not move.
        string trashMessage(Tidy.Plan p)
        {
            var n = p.Candidates.Count;
            var t = L($"{ByteString(p.Bytes)} in {n} file{(n == 1 ? "" : "s")}. The copy being kept of each stays where it is. You can put them back with Ctrl+Z, or from the Recycle Bin until it is emptied.");
            if (p.Richer > 0)
                t += L($" {p.Richer} more stay where they are: each holds a date, a place or a camera name the kept copy lacks.");
            if (p.InPhotosLibrary > 0)
                t += L($" {p.InPhotosLibrary} inside your Photos library stay: delete those in Photos.");
            if (engine.UndecidedEdits > 0)
                t += L(" Edited copies you have not decided on are not touched.");
            return t;
        }

        async void confirmTrash()
        {
            var p = engine.TidyPlan;
            var n = p.Candidates.Count;
            if (n == 0) return;
            if (await Dialogs.Confirm(L($"Move {n} extra cop{(n == 1 ? "y" : "ies")} to the Recycle Bin?"), trashMessage(p),
                                      L("Move to the Recycle Bin"), L("Cancel")))
            {
                engine.TidyNow();
                Ui.Invalidate();
            }
        }

        var head = VStack(Align.Stretch, D.Space.S,
            HStack(Align.Start, D.Space.M,
                StepHeading(title, detail).Grow(),
                Btn(() => showSetting.Value ? L("Hide setting") : L("How alike is a duplicate?"), () => { showSetting.Value = !showSetting.Value; if (showSetting.Value) engine.LoadDialPreviews(); }, icon: "slider.horizontal.3")
                    .Tip(L("How similar two photos must look before they are compared pixel by pixel. Each setting is tried on your photos before you apply it."))).FillW(),
            If(() => showSetting.Value, () => Scroll(MatchingDial(showLabel: false).Pad(0, D.Space.S, 0, 0)).MaxH(380))
        ).Pad(24);

        return Docked(new[] { head, Divider() }, GroupsView(),
            StepFooter(footerNote,
                // the extras can go from here, a folder on its own included: to the Recycle
                // Bin, where each can be put back (asked for: delete duplicates without saving)
                Btn(L("Move extras to the Recycle Bin…"), confirmTrash, icon: "trash")
                    .Visible(() => engine.TidyPlan.Candidates.Count > 0).Disabled(() => engine.Progress.Running)
                    .Tip(L("The extra copies go to the Recycle Bin; the copy being kept of each stays. Ctrl+Z or the Recycle Bin puts them back.")),
                Btn(() => { var n = engine.UndecidedEdits; return L($"Keep all {n} edited pair{(n == 1 ? "" : "s")} as separate photos"); }, () => engine.KeepAllSeparate())
                    .Visible(() => engine.UndecidedEdits > 0).Disabled(() => engine.Progress.Running)
                    .Tip(L("Say “different” to every edited copy still undecided. Ctrl+Z undoes it.")),
                Btn(L("Continue to Time & place"), () => engine.Step = Guide.Step.Places, prominent: true, icon: "arrow.right")));
    });

    // MARK: - 3. time & place

    private enum PlacesMode { Auto, Manual }

    public static Control PlacesStep() => Switch(() => engine.Stats.Files, _ =>
    {
        // Anything the automatic side still needs the person for: contradictions,
        // unclear days, and places worked out but not yet accepted.
        int autoOpen() => engine.Audit.Count + engine.Ballots.Count + engine.WorkedOutPlaces;
        int questions() => engine.PlaceQuestions;

        // Nothing automatic left to decide but photos still missing: open on the grid.
        var mode = new State<PlacesMode>(autoOpen() == 0 && engine.Missing.Either > 0 && !engine.MissingSettled ? PlacesMode.Manual : PlacesMode.Auto);

        string title()
        {
            var m = engine.Missing;
            if (m.Either == 0) return L("Every photo has a date and a place");
            return L($"{Num(m.Either)} photo{(m.Either == 1 ? "" : "s")} still need{(m.Either == 1 ? "s" : "")} a date or a place");
        }
        string detail()
        {
            var s = engine.Stats;
            return L($"{Num(s.Dated)} of {Num(s.Assets)} dated")
                + (s.GuessedTime > 0 ? L($" ({Num(s.GuessedTime)} from the file's date only)") : "")
                + L($" · {Num(s.Zoned)} with a time zone · {Num(s.Located)} placed. ")
                + L("Dates, time zones and places are worked out from each photo, its copies and its neighbours in time. What cannot be known that way you can fill in by hand — many at once — or leave as it is. Nothing here changes your files; a clean library carries it.");
        }
        string? footerNote()
        {
            var m = engine.Missing;
            if (m.Either == 0) { var q = questions(); return q > 0 ? L($"{q} question{(q == 1 ? "" : "s")} under Worked out for you — answer, or carry on to Save.") : null; }
            var parts = string.Join(L(", "), new[] { m.Date > 0 ? L($"{Num(m.Date)} without a date") : null, m.Place > 0 ? L($"{Num(m.Place)} without a place") : null }.Where(x => x != null));
            return engine.MissingSettled ? L($"Left as they are: {parts}.") : parts + L(". Optional: you can save without them.");
        }

        var head = VStack(Align.Stretch, D.Space.M,
            StepHeading(title, detail),
            Segments(() => mode.Value, v => mode.Value = v,
                (PlacesMode.Auto, () => questions() > 0 ? L($"Worked out for you  ({Num(questions())})") : L("Worked out for you")),
                (PlacesMode.Manual, () => engine.Missing.Either > 0 ? L($"Fill in by hand  ({Num(engine.Missing.Either)})") : L("Fill in by hand")))
        ).Pad(24);

        var body = Switch(() => mode.Value, m => m == PlacesMode.Auto
            ? AutoPlaces(() => { engine.SetFillFilter(Manual.Filter.WorkedOut); mode.Value = PlacesMode.Manual; })
            : FillView());

        return Docked(new[] { head, Divider() }, body,
            StepFooter(footerNote,
                Switch(() => (engine.Missing.Either > 0, engine.MissingSettled), k => !k.Item1 ? null
                    : k.Item2 ? Btn(L("Look again"), () => engine.LookAgainAtMissing())
                    : Btn(L("Leave the rest as they are"), () => engine.SkipMissing()).Disabled(() => engine.Progress.Running)
                        .Tip(L("Go on without a date or place for these. A clean library keeps them under Undated, with their file names. Ctrl+Z undoes this."))),
                Btn(L("Continue to Save"), () => engine.Step = Guide.Step.Save, prominent: true, icon: "arrow.right")));
    });

    /// What the app worked out on its own, and the few things it puts to you: times
    /// that contradict their place, days whose time zone the evidence cannot settle,
    /// and how far a photo without GPS may borrow a place.
    public static Control AutoPlaces(Action fixByHand)
    {
        Engine.StatsState s() => engine.Stats;
        engine.LoadDialPreviews();
        var nothing = Card(HStack(D.Space.M,
            Icon("checkmark.seal.fill", 33, D.Keep),
            VStack(Align.Start, 2,
                Text(L("Nothing here needs you"), 24, FontWeight.SemiBold),
                Text(() => engine.Missing.Either > 0
                    ? L("No time contradicts its place and no day's zone is in doubt. What is still missing, nothing in the photos can tell — fill it in by hand, or leave it.")
                    : L("No time contradicts its place, no day's zone is in doubt, and every photo has a date and a place."), 18, tone: D.Secondary).Wrap()).Grow()).FillW());

        return Page(1150, VStack(Align.Stretch, D.Space.L,
            HStack(Align.Stretch, D.Space.M,
                CoverageCard(L("Dated"), () => s().Dated, () => s().Assets,
                    () => s().GuessedTime > 0 ? L($"{s().GuessedTime} from the file's timestamp only") : L("all read from the photo")).Grow(),
                CoverageCard(L("Time zone"), () => s().Zoned, () => s().Assets,
                    () => L("tells apart a morning in Tokyo from the same clock time at home")).Grow(),
                CoverageCard(L("Placed"), () => s().Located, () => s().Assets,
                    () => s().InferredPlace > 0 ? L($"{s().InferredPlace} worked out from the same day") : L("all measured")).Grow()).FillW(),
            IconLabel(L("Still reading — these fill in as it goes."), "hourglass", 18).Left().Visible(() => engine.Progress.Running),
            VStack(Align.Stretch, D.Space.L,
                HStack(D.Space.S,
                    SectionLabel(L("Places worked out, by area")),
                    Badge(() => L($"{Num(engine.WorkedOutPlaces)} PHOTOS · {engine.PlaceGroups.Count} AREAS"), D.Attention)).Left(),
                Text(L("These photos carry no GPS; their place was taken from photos of the same day, a photo near in time, or the same folder. Look through each area: if some are wrong, give them their real place under Fill in by hand first — they leave the area — then accept the rest."), 15, tone: D.Secondary).Wrap(),
                ForEach(() => engine.PlaceGroups, g => g.Signature, g => PlaceGroupCard(g, fixByHand), new Flex { Spacing = D.Space.L })
            ).Visible(() => engine.PlaceGroups.Count > 0),
            If(() => engine.Audit.Count > 0 || engine.Corrected > 0, ChecksSection),
            If(() => engine.Ballots.Count > 0, BallotsSection),
            nothing.Visible(() => engine.Audit.Count == 0 && engine.Ballots.Count == 0 && engine.PlaceGroups.Count == 0 && !engine.Progress.Running),
            SectionLabel(L("How far a photo without GPS may borrow a place")).Left(),
            PlaceDials(showLabel: false)));
    }

    /// One area's worked-out places: every photo, so the odd one out can be spotted.
    public static Control PlaceGroupCard(Engine.PlaceGroup group, Action fixByHand)
    {
        const int shown = 48;
        var showAll = new State<bool>(false);
        var n = group.Rows.Count;

        Control cell(Manual.Row r) =>
            VStack(Align.Start, 3,
                Thumb(r.Path, 84),
                Text(r.LocalTime is { } t ? PrettyDay(t) : L("no date"), 13, tone: D.Secondary).Truncate())
            .OnTap(() => engine.Inspect(r.Id)).Tip(L("Why this place? Open in Decisions"));

        var grid = Switch(() => showAll.Value, all =>
        {
            var g = new WrapGrid { MinCell = 84, MaxCell = 96, Gap = 8, RowGap = 10 };
            foreach (var r in all ? group.Rows : group.Rows.Take(shown)) g.Children.Add(cell(r));
            return g;
        });

        return Card(VStack(Align.Stretch, D.Space.M,
            HStack(D.Space.S,
                Icon("mappin.and.ellipse", 22, D.Attention),
                Text(group.Label, 26, FontWeight.SemiBold),
                Text(L($"{n} photo{(n == 1 ? "" : "s")} · {group.Span}"), 18, tone: D.Secondary).Truncate().Grow(),
                Btn(L("Fix some by hand"), fixByHand)
                    .Tip(L("Open the grid of worked-out places: select the wrong ones and give them their real place. They leave this area.")),
                Btn(L($"Accept all {n}"), () => engine.ConfirmPlaces(group.Rows), prominent: true).Disabled(() => engine.Progress.Running)).FillW(),
            Text(group.How + " · " + PrettyPlace(group.Lat, group.Lon), 15, tone: D.Tertiary).Wrap(),
            grid,
            n > shown ? LinkBtn(() => showAll.Value ? L("Show fewer") : L($"Show all {n}"), () => showAll.Value = !showAll.Value).Left() : null));
    }

    // MARK: - 4. save

    private enum SaveChoice { None, Copy, Tidy }

    public static Control SaveStep()
    {
        var choice = new State<SaveChoice>(engine.WrittenCount > 0 ? SaveChoice.Copy : SaveChoice.None);
        // dev aid, like PM_STEP: `PM_CHOICE=copy` or `tidy` opens that card
        switch (Env("PM_CHOICE"))
        {
            case "copy": choice.Value = SaveChoice.Copy; break;
            case "tidy": choice.Value = SaveChoice.Tidy; break;
        }

        string summary()
        {
            var s = engine.Stats; var m = engine.Missing;
            // after a complete move the folders read are empty: say where the photos are
            if (s.Assets == 0 && engine.WrittenCount > 0 && engine.OutputRoot is { } r)
                return L($"{Num(engine.WrittenCount)} files are in {Paths.FileName(r)}. Nothing is left to save.");
            var t = L($"{Num(s.Assets)} photo{(s.Assets == 1 ? "" : "s")}");
            if (s.Duplicates > 0) t += L($", {Num(s.Duplicates)} extra cop{(s.Duplicates == 1 ? "y" : "ies")} to leave out");
            t += L($" · {s.PctDated}% dated · {s.PctLocated}% placed.");
            // Only an undated photo goes under Undated; one with a date and no place is
            // filed by its date like the rest (the line used to count both).
            if (m.Date > 0) t += L($" {Num(m.Date)} without a date go under Undated, keeping their names.");
            if (m.Place > 0) t += L($" {Num(m.Place)} without a place are filed by date, with no place written.");
            return t;
        }

        Control option(SaveChoice c, string icon, string title, string text)
        {
            var card = Box(VStack(Align.Start, 6,
                    Icon(icon, 34, D.Accent, 1.6),
                    Text(title, 24, FontWeight.SemiBold),
                    Text(text, 18, tone: D.Secondary).Wrap()),
                D.Surface, D.Hairline, D.Radius.Card, new Thickness(D.Space.Xl));
            card.MinHeight = 150;
            card.BoxShadow = new BoxShadows(new BoxShadow { Blur = 8, OffsetY = 2, Color = Color.FromArgb(13, 0, 0, 0) });
            card.Bind(b =>
            {
                var on = choice.Value == c;
                b[!Border.BorderBrushProperty] = D.Res(on ? D.Accent : D.Hairline);
                b.BorderThickness = new Thickness(on ? 2 : 1);
            });
            return PlainBtn(card, () => choice.Value = c).Grow();
        }

        return Page(1150, VStack(Align.Stretch, D.Space.L,
            StepHeading(() => L("Save the result"), summary),
            HStack(Align.Stretch, D.Space.M,
                option(SaveChoice.Copy, "square.and.arrow.down.on.square", L("Save a clean library"),
                       L("A new folder with one file per photo, named by when it was taken — duplicates left out, dates and places written in. Your originals stay as they are unless you choose to move them.")),
                option(SaveChoice.Tidy, "trash", L("Tidy in place"),
                       L("Move the extra copies to the Recycle Bin, where you can put them back. Nothing else changes."))).FillW(),
            Switch(() => choice.Value, c => c switch
            {
                SaveChoice.Copy => WriteView(showIntro: false).MinH(620),
                SaveChoice.Tidy => TidyView(),
                _ => null,
            })));
    }
}

/// A step footer's row: the note on the left takes what the buttons leave, and the
/// buttons sit on the right at their natural width. When even they do not fit (the
/// narrowest window, three buttons), all but the last — the way on — give up width
/// in proportion, so nothing is pushed out of the window.
internal sealed class FooterRow : Panel
{
    public double Spacing { get; set; }
    private double[] widths = Array.Empty<double>();

    protected override Size MeasureOverride(Size available)
    {
        var kids = Children.ToList();
        if (kids.Count == 0) return default;
        var actions = kids.Skip(1).Where(c => c.IsVisible).ToList();
        foreach (var c in actions) c.Measure(new Size(double.PositiveInfinity, available.Height));
        var natural = actions.Select(c => c.DesiredSize.Width).ToArray();
        var gaps = Spacing * actions.Count;   // one before each button, after the note
        var total = natural.Sum() + gaps;
        widths = natural;
        if (!double.IsInfinity(available.Width) && total > available.Width && actions.Count > 1)
        {
            var give = natural.Take(actions.Count - 1).Sum();
            var excess = total - available.Width;
            widths = natural.Select((w, i) => i == actions.Count - 1 || give <= 0 ? w : Math.Max(60, w - excess * w / give)).ToArray();
            for (var i = 0; i < actions.Count; i++) actions[i].Measure(new Size(widths[i], available.Height));
        }
        var used = widths.Sum() + gaps;
        var noteWidth = double.IsInfinity(available.Width) ? double.PositiveInfinity : Math.Max(0, available.Width - used);
        kids[0].Measure(new Size(noteWidth, available.Height));
        var h = Math.Max(kids[0].DesiredSize.Height, actions.Count == 0 ? 0 : actions.Max(c => c.DesiredSize.Height));
        return new Size(double.IsInfinity(available.Width) ? used + kids[0].DesiredSize.Width : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = Children.ToList();
        if (kids.Count == 0) return final;
        var actions = kids.Skip(1).Where(c => c.IsVisible).ToList();
        double x = final.Width;
        for (var i = actions.Count - 1; i >= 0; i--)
        {
            var w = i < widths.Length ? widths[i] : actions[i].DesiredSize.Width;
            x -= w;
            actions[i].Arrange(new Rect(x, 0, w, final.Height));
            x -= Spacing;
        }
        kids[0].Arrange(new Rect(0, 0, Math.Max(0, x), final.Height));
        return final;
    }
}
