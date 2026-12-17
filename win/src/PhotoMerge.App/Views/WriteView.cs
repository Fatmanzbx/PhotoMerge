using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

public static partial class Views
{
    /// `PM_LIST` opens the file-by-file list once per launch, not on every rebuild.
    private static bool planListOpened;

    /// Write a clean, merged copy: one file per photograph, dated and placed, in a
    /// folder you choose. The summary is computed before anything is written, so the
    /// consequences are visible first (PLAN §3: understand, then act).
    /// `showIntro`: off in the guided Save step, whose card above already says the same.
    public static Control WriteView(bool showIntro = true) =>
        // After a complete move there is nothing left to analyse, but there is a library:
        // Undo and Show in File Explorer must still be reachable (review 3, 10).
        Switch(() => engine.Stats.Assets == 0 && engine.WrittenCount == 0 && engine.ActReport == null, none =>
    {
        if (none)
            return EmptyState("square.and.arrow.down.on.square", L("Nothing to write yet"),
                              L("Analyse a folder first. The merged copy is built from what the analysis found."));
        engine.LoadAct();
        var confirmUndo = new State<bool>(false);
        // The move choices, folded away: a copy is what most people want, and the two
        // moves are for a disk too full for one (UX G8).
        var showMove = new State<bool>(engine.ActMode.Move);

        Control? page = null;
        // The whole save, file by file: before (`false`) or after (`true`).
        void listing(bool done) => ShowSheet(page!, done ? L("What this save did") : L("What saving will do"),
                                             close => PlanSheet(done, close), width: 920, height: 640, resizable: true);

        var col = VStack(Align.Stretch, D.Space.L,
            Switch(() => engine.Progress.Running ? null : engine.ActReport, r => r == null ? null : WriteResults(r, listing, confirmUndo)),
            showIntro ? WriteIntro() : null,
            WriteOriginals(showMove),
            WriteDestination(),
            Switch(() => (engine.ActSummary, engine.Stats.Duplicates, engine.WrittenCount), k => k.Item1 is { } s ? WriteSummary(s, listing) : null),
            WriteOptions(),
            WriteActions(confirmUndo),
            Switch(() => engine.ActReport, r => r != null && r.Failures.Count > 0 ? WriteFailures(r) : null));
        col.Margin = new Thickness(20);
        col.MaxWidth = 1150;
        col.HorizontalAlignment = HorizontalAlignment.Left;
        page = Scroll(col);

        // dev aid: `PM_LIST=before` or `after` opens the file-by-file list
        if (!planListOpened && Env("PM_LIST") is "before" or "after")
        {
            planListOpened = true;
            void open(object? _, VisualTreeAttachmentEventArgs __)
            {
                page.AttachedToVisualTree -= open;
                Ui.Post(() => listing(Env("PM_LIST") == "after"));
            }
            page.AttachedToVisualTree += open;
        }
        // dev aids for `--shot` (PM_SHOT_DO=…)
        DevActions["write.list.before"] = () => listing(false);
        DevActions["write.list.after"] = () => listing(true);
        DevActions["write.move"] = () => showMove.Value = true;
        DevActions["write.undo"] = () => confirmUndo.Value = true;
        HelpShots(page);
        return page;
    });

    /// A sheet over the main window. A `--shot` run has no desktop to put a second
    /// window on, so there the sheet takes the window's place, for its picture.
    private static void ShowSheet(Control from, string title, Func<Action, Control> content,
                                  double width = 640, double height = double.NaN, bool resizable = false)
    {
        if (Dialogs.Main == null)
        {
            if (TopLevel.GetTopLevel(from) is Window w)
            {
                var before = w.Content;
                w.Content = content(() => w.Content = before);
            }
            return;
        }
        _ = Dialogs.Sheet(title, content, width, height, resizable);
    }

    /// What the save just did, in one place (UX G5): the status line alone was easy
    /// to miss and said nothing about what was left out or where originals went.
    private static Control WriteResults(Act.Report r, Action<bool> listing, State<bool> confirmUndo)
    {
        var last = engine.LastSave;
        var move = last?.Mode.Move ?? false;
        var n = r.Written + r.Moved;
        var title = r.Stopped ? L($"Stopped — {n} saved so far. Continue whenever you like.")
            : r.Failed > 0 ? L($"Saved {n} photo{(n == 1 ? "" : "s")}; {r.Failed} could not be")
            : L("Your clean library is ready");
        var warn = r.Failed > 0 || r.Stopped;
        var tone = warn ? D.Attention : D.Keep;
        var gone = r.Released + r.Extras.Moved;

        // icon: the nearest in the set to exclamationmark.circle.fill
        var heading = HStack(Align.Start, 10,
            Icon(warn ? "exclamationmark.triangle.fill" : "checkmark.circle.fill", 26, tone).Pad(0, 3, 0, 0),
            Text(title, 26, FontWeight.SemiBold, tone).Wrap().Grow()).FillW();

        var metrics = HStack(Align.Start, 22,
            Metric(() => $"{n}", () => move ? L("files moved in") : L("files written and checked"), () => D.Keep),
            last is { } l1 && l1.LeftOut > 0 ? Metric(() => $"{l1.LeftOut}", () => L("extra copies left out")) : null,
            last is { } l2 && l2.LeftOut > 0 ? Metric(() => ByteString(l2.LeftOutBytes), () => L("not copied")) : null,
            r.Failed > 0 ? Metric(() => $"{r.Failed}", () => L("not written"), () => D.Attention) : null).Left();

        // icons: the nearest in the set to xmark.bin and photo.on.rectangle
        var lines = VStack(Align.Stretch, 6,
            !move ? WriteLine("lock.shield", L("Your originals were not touched."), true)
            : last?.Mode.Removal == Act.Removal.Trash
                ? WriteLine("trash", L($"{gone} originals and extra copies are in the Recycle Bin. Put them back under Tidy in place, or from the Recycle Bin."), gone > 0)
                : WriteLine("trash", L($"{gone} originals and extra copies were removed, each only after its copy was checked."), gone > 0),
            WriteLine("questionmark.folder", L($"{r.Parked} look-alike{(r.Parked == 1 ? "" : "s")} set aside in “{Paths.FileName(r.ParkFolder ?? "")}” for you to check."), r.Parked > 0),
            // Windows: there is no Photos library of the person's own, only one on a Mac's drive
            WriteLine("photo.on.rectangle.angled", L($"{r.LeftInPhotos} copied out of a Photos library, which is never changed."), r.LeftInPhotos > 0),
            WriteLine("exclamationmark.triangle", L($"{r.NotReleased} original{(r.NotReleased == 1 ? "" : "s")} could not be removed and {(r.NotReleased == 1 ? "is" : "are")} in both places."), r.NotReleased > 0),
            WriteLine("arrow.uturn.backward", move ? L("Undo removes what this save wrote and puts moved photos back.")
                                                   : L("Undo removes the files this save wrote, and nothing else."), n > 0));

        var buttons = HStack(D.Space.M,
            engine.OutputRoot is { } root && n > 0 ? Btn(L("Show in File Explorer"), () => Platform.Open(root), prominent: true) : null,
            Btn(L("See every file…"), () => listing(true)),
            Spacer(),
            WriteUndo(confirmUndo).Visible(() => engine.WrittenCount > 0)).FillW();

        return Card(VStack(Align.Stretch, D.Space.M, heading, metrics, lines, buttons));
    }

    private static Control WriteIntro() =>
        VStack(Align.Stretch, D.Space.Xs,
            Text(L("A merged copy of your library"), 28, FontWeight.SemiBold).Wrap(),
            Text(L("One file per photograph — the best copy, with every duplicate left out — named by when it was taken, with the dates, timezones and places worked out here written into it. It is a new folder, and every file in it is read back and checked against its original before it counts as written. Below, you choose what happens to the originals."), 18, tone: D.Secondary).Wrap());

    /// A radio mark: `largecircle.fill.circle` when on, `circle` when off.
    private static Control RadioMark(bool on)
    {
        var p = new Panel { Width = 18, Height = 18 };
        var ring = new Ellipse { StrokeThickness = 1.5 };
        ring[!Shape.StrokeProperty] = D.Res(on ? D.Accent : D.Secondary);
        p.Children.Add(ring);
        if (on)
        {
            var dot = new Ellipse { Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            dot[!Shape.FillProperty] = D.Res(D.Accent);
            p.Children.Add(dot);
        }
        return p;
    }

    /// A switch at the right of its label, kept in step with `get`.
    private static Control WriteToggle(Control label, Func<bool> get, Action<bool> set)
    {
        var sw = new ToggleSwitch { OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        sw.Bind(t => { var v = get(); if (t.IsChecked != v) t.IsChecked = v; });
        sw.IsCheckedChanged += (_, _) =>
        {
            var v = sw.IsChecked == true;
            if (v == get()) return;
            set(v);
            Ui.Invalidate();
        };
        return HStack(D.Space.M, label.Grow(), sw).FillW();
    }

    /// Copy or move. A copy needs the library's size again; a nearly full disk has no
    /// such room, so the originals can instead leave as their clean copies arrive.
    private static Control WriteOriginals(State<bool> showMove)
    {
        static void set(bool move, Act.Removal removal) =>
            engine.SetActMode(engine.ActMode with { Move = move, Removal = removal, LookAlikes = false });

        static Control row(bool on, string title, string text, Action pick) =>
            PlainBtn(HStack(Align.Start, D.Space.S,
                RadioMark(on).Pad(0, 4, 0, 0),
                VStack(Align.Stretch, 1,
                    Text(title, 20, FontWeight.Medium).Wrap(),
                    Text(text, 15, tone: D.Secondary).Wrap()).Grow()).FillW(), pick);

        var card = Card(Switch(() => (engine.ActMode, showMove.Value, engine.MoveExtras), k =>
        {
            var (m, open, x) = k;
            var kids = new List<Control?>
            {
                row(!m.Move, L("Keep them — make a copy"),
                    L("Nothing in your folders changes. Needs free space for the whole clean library."), () => set(false, Act.Removal.Trash)),
                PlainBtn(HStack(8,
                        Icon(open ? "chevron.down" : "chevron.right", 15, D.Secondary),
                        Text(m.Move ? L("More options for a full disk — a move is chosen") : L("More options for a full disk"),
                             17, FontWeight.Medium, D.Secondary).Wrap().Grow()).FillW(),
                    () => showMove.Value = !showMove.Value),
            };
            if (open)
            {
                var more = new List<Control?>
                {
                    row(m.Move && m.Removal == Act.Removal.Trash, L("Move — send originals to the Recycle Bin"),
                        L("You can put them back. The Recycle Bin keeps their space until you empty it, so this needs about as much free space as a copy."),
                        () => set(true, Act.Removal.Trash)),
                    row(m.Move && m.Removal == Act.Removal.Delete, L("Move — remove each original once its copy is checked"),
                        L("Uses the least space: the space in use stays about level, and ends lower by the extra copies. Removed originals do not go to the Recycle Bin and cannot be brought back."),
                        () => set(true, Act.Removal.Delete)),
                };
                if (m.Move)
                {
                    more.Add(Divider());
                    // icons: the nearest in the set to doc.on.doc, photo.on.rectangle, arrow.triangle.2.circlepath
                    more.Add(VStack(Align.Stretch, 6,
                        WriteLine("square.on.square", L($"{x.Identical} identical extra cop{(x.Identical == 1 ? "y is" : "ies are")} removed first ({ByteString(x.Bytes)})"), x.Identical > 0),
                        x.LookAlikes > 0
                            ? WriteToggle(VStack(Align.Stretch, 1,
                                    Text(L($"Also remove {x.LookAlikes} extra cop{(x.LookAlikes == 1 ? "y that only looks" : "ies that only look")} the same ({ByteString(x.LookAlikeBytes)})"), 20).Wrap(),
                                    Text(L("Resized or re-compressed versions of a photo whose best copy is kept. Left off, they are moved — not removed — to a folder beside the library, “… look-alikes to check”, each named after the photo it resembles."), 15, tone: D.Secondary).Wrap()),
                                () => engine.ActMode.LookAlikes,
                                v => { engine.ActMode = engine.ActMode with { LookAlikes = v }; engine.RefreshActSummary(); })
                            : null,
                        WriteLine("photo.on.rectangle.angled", L($"{x.InPhotos} extra cop{(x.InPhotos == 1 ? "y" : "ies")} inside a Photos library stay there — nothing is ever taken out of one"), x.InPhotos > 0),
                        WriteLine("arrow.uturn.forward", L("A move that is stopped can be continued: every step is recorded before it is taken."), true)));
                }
                kids.Add(VStack(Align.Stretch, D.Space.M, more.ToArray()).Pad(D.Space.L, 0, 0, 0));
            }
            return VStack(Align.Stretch, D.Space.M, kids.ToArray());
        })).Disabled(() => engine.Progress.Running);

        return VStack(Align.Stretch, D.Space.S,
            SectionLabel(L("Your originals")).Left(),
            card);
    }

    private static Control WriteDestination()
    {
        async void choose()
        {
            var picked = await Dialogs.PickFolders(L("Choose an empty folder for the merged copy. It must not be inside a folder you are analysing."), multiple: false);
            if (picked.Count == 0) return;
            engine.SetDestination(picked[0]);
            Ui.Invalidate();
        }
        return Card(HStack(D.Space.M,
            Icon("folder.badge.plus", 22, D.Accent),
            VStack(Align.Stretch, 2,
                Text(() => engine.OutputRoot is { } r ? Paths.FileName(r) : L("No destination chosen"), 22, FontWeight.Medium).Truncate(),
                Text(() => engine.OutputRoot ?? "", 15, tone: D.Secondary).Truncate(middle: true).Visible(() => engine.OutputRoot != null),
                Text(() => engine.ActError ?? "", 15, tone: D.Attention).Wrap().Visible(() => engine.ActError != null),
                Text(() => L($"Needs about {ByteString(engine.ActSpace.Need)} free here, including 1 GB kept spare so your PC keeps running; {ByteString(engine.ActSpace.Free)} is free."), 15, tone: D.Secondary).Wrap()
                    .Visible(() => engine.ActError == null && engine.OutputRoot != null && engine.ActSpace.Need > 0),
                Text(() => engine.ActOtherLibrary is { } other
                        ? L($"This catalog already keeps track of a clean library in {Paths.FileName(other)}. Starting another here stops tracking that one: its files stay, but it can no longer be continued or removed from here.")
                        : "", 15, tone: D.Attention).Wrap()
                    .Visible(() => engine.ActOtherLibrary != null && !engine.ActReplacing),
                Btn(L("Start a new library here"), () => engine.ReplaceLibrary()).Left()
                    .Visible(() => engine.ActOtherLibrary != null && !engine.ActReplacing)).Grow(),
            Btn(() => engine.OutputRoot == null ? L("Choose…") : L("Change…"), choose).Disabled(() => engine.Progress.Running)).FillW());
    }

    /// A line of a summary: an icon and a sentence, or nothing when `show` is false.
    private static Control? WriteLine(string icon, string text, bool show, bool inferred = false) => !show ? null :
        HStack(Align.Start, 8,
            Icon(icon, 18, inferred ? D.Attention : D.Secondary).Pad(0, 3, 0, 0),
            Text(text, 18).Wrap().Grow()).FillW();

    private static Control WriteSummary(Act.Summary s, Action<bool> listing)
    {
        var dupes = engine.Stats.Duplicates;
        var written = engine.WrittenCount;
        var sample = s.Sample.Count == 0 ? null : VStack(Align.Stretch, 2,
            new Control?[] { Text(L("First files, as they will be named"), 15, FontWeight.Medium, D.Secondary) }
                .Concat(s.Sample.Select(x => (Control?)Text(x, 20, tone: D.Secondary).Mono().Truncate(middle: true)))
                .Append(LinkBtn(L("See every file, and every copy left out…"), () => listing(false), 17).Left().Pad(0, 4, 0, 0))
                .ToArray());

        return VStack(Align.Stretch, D.Space.S,
            SectionLabel(L("What will be written")).Left(),
            Card(VStack(Align.Stretch, D.Space.M,
                HStack(Align.Start, 22,
                    Metric(() => $"{s.Photographs}", () => L("photographs")),
                    Metric(() => $"{s.Clips}", () => L("live clips")),
                    Metric(() => $"{dupes}", () => L("duplicates left out"), () => dupes > 0 ? D.Keep : null),
                    Metric(() => ByteString(s.Bytes), () => L("to write")),
                    written > 0
                        ? Metric(() => $"{written}", () => L("already written"), () => D.Keep,
                                 fraction: () => s.Files > 0 ? (double)written / s.Files : null)
                        : null).Left(),
                Divider(),
                VStack(Align.Stretch, 6,
                    // icons: the nearest in the set to calendar, location, location.fill.viewfinder,
                    // globe, questionmark.folder, clock.badge.questionmark, textformat, checkmark.seal
                    WriteLine("calendar", L($"{s.DatesFilled} photographs gain a capture date they had only outside the file"), s.DatesFilled > 0),
                    WriteLine("location", L($"{s.PlacesRead} gain a place from their Takeout sidecar"), s.PlacesRead > 0),
                    WriteLine("location.fill.viewfinder", L($"{s.PlacesWorkedOut} gain a place estimated from other photographs"), s.PlacesWorkedOut > 0, inferred: true),
                    WriteLine("globe", L($"{s.ZonesWorkedOut} gain a time zone estimated from other photographs"), s.ZonesWorkedOut > 0, inferred: true),
                    WriteLine("questionmark.folder", L($"{s.Undated} go to Undated/ under their own names — no date to go by"), s.Undated > 0),
                    WriteLine("clock.badge.questionmark", L($"{s.InUTC} {(s.InUTC == 1 ? "has" : "have")} no known time zone, so {(s.InUTC == 1 ? "its name uses" : "their names use")} UTC time, ending in Z"), s.InUTC > 0),
                    WriteLine("pencil", L($"Every file is renamed by when it was taken: {s.ExampleFrom} becomes {s.ExampleTo}"), s.ExampleFrom.Length > 0),
                    WriteLine("checkmark.seal", L("every date field is written, so no reader finds a stale one"), true)),
                sample)));
    }

    private static Control WriteOptions()
    {
        Control toggle(string title, string detail, Func<Act.Options, bool> get, Func<Act.Options, bool, Act.Options> set) =>
            WriteToggle(VStack(Align.Stretch, 1,
                    Text(title, 20).Wrap(),
                    Text(detail, 15, tone: D.Secondary).Wrap()),
                () => get(engine.ActOptions),
                v => engine.SetActOptions(set(engine.ActOptions with { }, v)));
        return VStack(Align.Stretch, D.Space.S,
            SectionLabel(L("What to write")).Left(),
            Card(VStack(Align.Stretch, D.Space.S,
                toggle(L("Write places estimated from other photographs"),
                       L("Places read from a file or its sidecar are always written. A file's own GPS is never replaced."),
                       o => o.WritePlaces, (o, v) => o with { WritePlaces = v }),
                toggle(L("Write time zones estimated from other photographs"),
                       L("Timezones read from the file, derived exactly, or chosen by you are always written."),
                       o => o.WriteInferredZones, (o, v) => o with { WriteInferredZones = v })
            ).Disabled(() => engine.Progress.Running)));
    }

    /// Everything is written and nothing is waiting: no "Continue moving…" to press.
    private static bool WriteAllDone =>
        engine.WrittenCount > 0 && (engine.ActSummary?.Photographs ?? 0) == 0 && !engine.Progress.Running;

    private static bool WriteShowingResults => engine.ActReport != null && !engine.Progress.Running;

    private static Control WriteActions(State<bool> confirmUndo)
    {
        async void start()
        {
            if (!engine.ActMode.Move) { engine.StartWrite(); return; }
            var ok = await Dialogs.Confirm(WriteMoveQuestion(), WriteMoveDetail(),
                ok: engine.ActMode.Removal == Act.Removal.Delete ? L("Move and remove originals") : L("Move, originals to the Recycle Bin"),
                cancel: L("Cancel"), destructive: true);
            if (ok) { engine.StartWrite(); Ui.Invalidate(); }
        }
        // with the results card showing, Show in File Explorer and Undo live there
        bool trailing() => engine.OutputRoot != null && engine.WrittenCount > 0 && !WriteShowingResults;
        return HStack(D.Space.M,
            HStack(8,
                Icon("checkmark.circle.fill", 18, D.Keep),
                Text(L("Everything is in the library"), 18, FontWeight.Medium, D.Keep)).Visible(() => WriteAllDone),
            Btn(() => engine.ActMode.Move ? (engine.WrittenCount > 0 ? L("Continue moving…") : L("Move into the clean library…"))
                                          : (engine.WrittenCount > 0 ? L("Continue writing") : L("Write merged copy")),
                start, prominent: true, icon: "square.and.arrow.down")
                .Disabled(() => engine.OutputRoot == null || engine.ActError != null || engine.Progress.Running
                                || (engine.ActOtherLibrary != null && !engine.ActReplacing))
                .Visible(() => !WriteAllDone),
            Btn(L("Show in File Explorer"), () => { if (engine.OutputRoot is { } r) Platform.Open(r); }).Visible(trailing),
            Spacer(),
            WriteUndo(confirmUndo).Visible(trailing)).FillW();
    }

    /// Undo, asked twice: the button, then what it will remove.
    private static Control WriteUndo(State<bool> confirmUndo) =>
        Switch(() => confirmUndo.Value, asking => asking
            ? HStack(D.Space.M,
                Text(() => L($"Remove the {engine.WrittenCount} written files?"), 18),
                Btn(L("Remove"), () => { confirmUndo.Value = false; engine.UndoWrite(); }, destructive: true),
                Btn(L("Keep"), () => confirmUndo.Value = false))
            : Btn(L("Undo…"), () => confirmUndo.Value = true)
                .Tip(() => engine.WrittenCount > 0 && engine.Stats.Assets == 0
                    ? L("Photos moved in unchanged go back where they came from. A rewritten copy is removed only while its original is back in place — put originals back from the Recycle Bin first.")
                    : L("Removes the files this wrote — only those still exactly as written. Your originals are not involved."))
                .Disabled(() => engine.Progress.Running));

    private static string WriteMoveQuestion() =>
        L($"Move your photos into {(engine.OutputRoot is { } r ? Paths.FileName(r) : "the clean library")}?");

    private static string WriteMoveDetail()
    {
        var m = engine.ActMode; var x = engine.MoveExtras;
        var extras = x.Identical + (m.LookAlikes ? x.LookAlikes : 0);
        var t = m.Removal == Act.Removal.Delete
            ? L("Each original is removed for good once its clean copy has been written and checked. This cannot be undone.")
            : L("Each original goes to the Recycle Bin once its clean copy has been written and checked. You can put them back until the Recycle Bin is emptied.");
        if (extras > 0) t += L($" {extras} extra cop{(extras == 1 ? "y goes" : "ies go")} first.");
        if (!m.LookAlikes && x.LookAlikes > 0) t += L($" {x.LookAlikes} look-alike{(x.LookAlikes == 1 ? " is" : "s are")} moved to a folder beside the library for you to check.");
        t += L(" Sidecar and other files that are not photos are left in place.");
        return t;
    }

    private static Control WriteFailures(Act.Report r)
    {
        var rows = r.Failures.Take(20).Select(f => (Control?)HStack(Align.Start, 8,
            Text(Paths.FileName(f.Item1), 20, FontWeight.Medium),
            Text(f.Item2, 20, tone: D.Secondary).Wrap().Grow()).FillW()).ToList();
        rows.Add(Text(L("Nothing half-written was left behind. Continuing tries these again."), 15, tone: D.Tertiary).Wrap());
        return VStack(Align.Stretch, D.Space.S,
            SectionLabel(L($"Not written — {r.Failed}")).Left(),
            Card(VStack(Align.Stretch, 4, rows.ToArray())));
    }

    // MARK: - the save, file by file

    private enum PlanPart { Photos, LeftOut, Parked }

    private sealed record PlanLine(int Id, PlanList.Row Row, PlanPart Part);

    /// Every file of a save, before or after: each photo and its name in the clean
    /// library, each extra copy left out and the photo it copies (UX G6). Read from the
    /// catalog; writes nothing unless the person saves the list as a CSV.
    public static Control PlanSheet(bool done, Action dismiss)
    {
        var rows = new State<List<PlanList.Row>?>(null);
        var part = new State<PlanPart>(PlanPart.Photos);
        async void load()
        {
            var r = await engine.PlanRows(done);
            Ui.Post(() => rows.Value = r);
        }
        load();
        DevActions["plan.leftout"] = () => part.Value = PlanPart.LeftOut;   // dev aid for `--shot`

        async void saveList()
        {
            if (rows.Value is not { Count: > 0 } all) return;
            var path = await Dialogs.SaveFile(done ? L("Save the list of what was saved") : L("Save the list of what will be saved"),
                                              done ? L("PhotoMerge — saved.csv") : L("PhotoMerge — to save.csv"), ("CSV", "csv"));
            if (path == null) return;
            engine.SaveList(all, path);
            Ui.Invalidate();
        }

        var body = Switch(() => rows.Value, all => all == null
            ? Spinner().Center()
            : PlanTable(all, part, done));

        var ok = Btn(L("Done"), dismiss);
        ok.IsDefault = true;
        return VStack(Align.Stretch, D.Space.M,
            Text(done ? L("What this save did") : L("What saving will do"), 26, FontWeight.SemiBold).Wrap(),
            Text(done ? L("Every file now in the clean library, and every extra copy that was left out.")
                      : L("Nothing has been written yet. Each photo, and the name it will have in the clean library; each extra copy, and the photo it is a copy of."),
                 16, tone: D.Secondary).Wrap(),
            body.Grow(),
            HStack(D.Space.M,
                Btn(L("Save the list as a spreadsheet (CSV)…"), saveList).Disabled(() => (rows.Value?.Count ?? 0) == 0),
                Spacer(),
                ok).FillW()
        ).Pad(24).MinW(820 - 48).MinH(560 - 48);
    }

    private static Control PlanTable(List<PlanList.Row> all, State<PlanPart> part, bool done)
    {
        List<PlanLine> lines(PlanPart p, Func<PlanList.Row, bool> keep) =>
            all.Where(keep).Select((r, i) => new PlanLine(i, r, p)).ToList();
        var photos = lines(PlanPart.Photos, r => r.KindValue is PlanList.Kind.Photo or PlanList.Kind.Clip);
        var left = lines(PlanPart.LeftOut, r => r.KindValue == PlanList.Kind.LeftOut);
        var parked = lines(PlanPart.Parked, r => r.KindValue == PlanList.Kind.Parked);

        // photos as counted everywhere else; a Live Photo's clip is listed, not counted
        var items = new List<(PlanPart, string)>
        {
            (PlanPart.Photos, L($"Photos  {photos.Count(l => l.Row.KindValue == PlanList.Kind.Photo)}")),
            (PlanPart.LeftOut, L($"Extra copies left out  {left.Count}")),
        };
        if (parked.Count > 0) items.Add((PlanPart.Parked, L($"Set aside to check  {parked.Count}")));

        static Grid columns(Control a, Control b)
        {
            var g = new Grid { ColumnSpacing = D.Space.L };
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            Grid.SetColumn(a, 0); Grid.SetColumn(b, 1);
            g.Children.Add(a); g.Children.Add(b);
            return g;
        }

        var header = columns(
            Text(L("File"), 15, FontWeight.SemiBold, D.Secondary),
            Text(() => part.Value == PlanPart.LeftOut ? L("Copy of (kept)") : part.Value == PlanPart.Parked ? L("Set aside as") : L("In the clean library"),
                 15, FontWeight.SemiBold, D.Secondary));
        header.Margin = new Thickness(D.Space.M, 6);

        Control row(PlanLine l)
        {
            var r = l.Row;
            var file = VStack(Align.Stretch, 1,
                Text(Paths.FileName(r.Source), 20).Truncate(),
                Text(Paths.Dir(r.Source), 11, tone: D.Secondary).Truncate(middle: true)).Tip(r.Source);
            Control other = l.Part == PlanPart.LeftOut
                ? Text(Paths.FileName(r.Kept), 20).Truncate().Tip(r.Kept)
                : Text(l.Part == PlanPart.Parked ? Paths.FileName(r.Target) : r.Target, 13,
                       tone: r.KindValue == PlanList.Kind.Clip ? D.Secondary : D.Primary).Mono().Truncate(middle: true)
                    .Tip(r.KindValue == PlanList.Kind.Clip ? L("Live Photo clip, beside its still") : r.Target);
            other.VerticalAlignment = VerticalAlignment.Center;
            var g = columns(file, other);
            // the full width of the list: both columns line up from row to row
            g.HorizontalAlignment = HorizontalAlignment.Stretch;
            var box = Box(g, pad: new Thickness(D.Space.M, 5));
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (l.Id % 2 == 1) box.Bg(D.Track);
            return box;
        }

        var list = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            ItemTemplate = new FuncDataTemplate<PlanLine>((l, _) => l == null ? null : row(l), supportsRecycling: false),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(0)), new Setter(ListBoxItem.MinHeightProperty, 0.0),
                new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            },
        });
        list.Bind(l =>
        {
            var want = part.Value switch { PlanPart.LeftOut => left, PlanPart.Parked => parked, _ => photos };
            if (!ReferenceEquals(l.ItemsSource, want)) l.ItemsSource = want;
        });

        var table = new DockPanel();
        var top = VStack(Align.Stretch, 0, header, Divider());
        DockPanel.SetDock(top, Dock.Top);
        table.Children.Add(top);
        table.Children.Add(list);

        return VStack(Align.Stretch, D.Space.M,
            Segments(() => part.Value, v => part.Value = v, items.ToArray()),
            Box(table, D.Surface, D.Hairline, D.Radius.Small).Grow(),
            Text(() => done && engine.LastSave?.Mode.Move == true
                    ? L("In a move, identical extra copies are removed or sent to the Recycle Bin as chosen; look-alikes are set aside unless you chose otherwise.")
                    : L("Extra copies are not copied into the clean library. They stay where they are."), 14, tone: D.Secondary).Wrap()
                .Visible(() => part.Value == PlanPart.LeftOut && left.Count > 0));
    }

    // MARK: - tidy in place

    /// Tidy in place: the extra copies to the Recycle Bin, restorable.
    public static Control TidyView() =>
        Card(Switch(() => (engine.TidyPlan.Candidates.Count, engine.TidyPlan.Bytes, engine.TidyPlan.InPhotosLibrary, engine.TidyPlan.Richer,
                           engine.Tidied, engine.TidyReasons), k =>
        {
            var p = engine.TidyPlan;
            int n = p.Candidates.Count, lib = p.InPhotosLibrary, richer = p.Richer, tidied = engine.Tidied;
            var bytes = p.Bytes;
            var reasons = engine.TidyReasons;
            async void confirm()
            {
                var ok = await Dialogs.Confirm(L($"Move {n} extra cop{(n == 1 ? "y" : "ies")} to the Recycle Bin?"),
                    L($"{ByteString(bytes)} in {n} file{(n == 1 ? "" : "s")}. The copy being kept of each stays where it is. You can put them back from here until the Recycle Bin is emptied."),
                    ok: L("Move to the Recycle Bin"), cancel: L("Cancel"));
                if (ok) { engine.TidyNow(); Ui.Invalidate(); }
            }
            var kids = new List<Control?>();
            if (n == 0 && lib == 0 && richer == 0)
                kids.Add(IconLabel(tidied > 0 ? L("No extra copies are left to move.") : L("There are no extra copies to move."),
                                   "checkmark.circle.fill", 20, D.Keep).Left());
            else if (n > 0)
            {
                kids.Add(Text(L($"{n} extra cop{(n == 1 ? "y" : "ies")} · {ByteString(bytes)}"), 26, FontWeight.SemiBold).Wrap());
                kids.Add(Text(L("Each goes to the Recycle Bin only if the copy being kept is still there and unchanged — the last copy of a photo is never moved. You can put them back from here, with Ctrl+Z, or from the Recycle Bin itself."), 18, tone: D.Secondary).Wrap());
                kids.Add(Btn(L($"Move {n} to the Recycle Bin…"), confirm, prominent: true, icon: "trash")
                    .Disabled(() => engine.Progress.Running).Left());
            }
            if (lib > 0)
                // Windows: the Photos library can only be a Mac's, on a drive plugged into this PC
                kids.Add(HStack(Align.Start, 8,
                    Icon("exclamationmark.triangle.fill", 18, D.Attention).Pad(0, 3, 0, 0),
                    Text(L($"{lib} extra cop{(lib == 1 ? "y is" : "ies are")} inside a Mac's Photos library and cannot be tidied from here — moving files out of a Photos library damages it. Delete them in Photos on the Mac, or save a clean library instead."), 18).Wrap().Grow()).FillW());
            if (richer > 0)
                // icon: the nearest in the set to info.circle.fill
                kids.Add(HStack(Align.Start, 8,
                    Icon("info.circle", 18, D.Attention).Pad(0, 3, 0, 0),
                    Text(L($"{richer} extra cop{(richer == 1 ? "y holds" : "ies hold")} a date, a place or a camera name that the copy being kept does not, so {(richer == 1 ? "it stays" : "they stay")} where {(richer == 1 ? "it is" : "they are")}. Choose that copy as the one to keep, or save a clean library, which writes the date and place into the kept copy."), 18).Wrap().Grow()).FillW());
            // Why the last Tidy left some copies where they were. A drive without a
            // Recycle Bin (a network share, a memory card) refuses rather than deletes.
            if (reasons.Count > 0)
            {
                const int shown = 12;
                var list = new List<Control?>
                {
                    Text(L($"{reasons.Count} cop{(reasons.Count == 1 ? "y was" : "ies were")} left where {(reasons.Count == 1 ? "it was" : "they were")}"), 18, FontWeight.Medium).Wrap(),
                };
                list.AddRange(reasons.Take(shown).Select(r => (Control?)Text(r, 15, tone: D.Secondary).Wrap()));
                if (reasons.Count > shown) list.Add(Text(L($"…and {reasons.Count - shown} more"), 15, tone: D.Tertiary));
                kids.Add(HStack(Align.Start, 8,
                    Icon("exclamationmark.triangle.fill", 18, D.Attention).Pad(0, 3, 0, 0),
                    VStack(Align.Stretch, 3, list.ToArray()).Grow()).FillW());
            }
            if (tidied > 0)
            {
                kids.Add(Divider());
                kids.Add(HStack(D.Space.M,
                    Text(L($"{tidied} file{(tidied == 1 ? "" : "s")} put in the Recycle Bin by PhotoMerge — extra copies, and originals of a move"), 18, tone: D.Secondary).Wrap().Grow(),
                    Btn(L("Put them all back"), () => engine.PutBack()).Disabled(() => engine.Progress.Running)).FillW());
            }
            return VStack(Align.Stretch, D.Space.M, kids.ToArray());
        }));
}
