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
    /// Any asset, and the whole chain behind it (PLAN §5, "why is this here?").
    /// Opens on what was *worked out* — the things worth checking — not on the 95% that
    /// was simply read off a file.
    public static Control DecisionsView() => Switch(() => engine.Stats.Assets == 0, none =>
    {
        if (none)
            return EmptyState("questionmark.bubble", L("Nothing to explain yet"),
                L("After an analysis, every photograph's date, timezone and place can be traced back to the evidence here."));

        engine.LoadDecisions();

        string countLabel()
        {
            int n = engine.DecisionTotal, shown = engine.DecisionRows.Count;
            return n > shown ? L($"{shown} of {n}") : $"{n}";
        }

        string emptyMessage(Decisions.Filter f) => f switch
        {
            Decisions.Filter.Inferred => L("Every date, timezone and place was read straight off a photograph."),
            Decisions.Filter.Chosen => L("You haven't settled any timezones yourself."),
            _ => L("No photograph matches this filter."),
        };

        async void export()
        {
            var path = await Dialogs.SaveFile(L("Export findings"), "PhotoMerge findings.csv", (L("CSV (one row per photograph)"), "csv"), ("JSON", "json"));
            if (path != null) { engine.ExportFindings(path); Ui.Invalidate(); }
        }

        // MARK: the list

        var picker = new ComboBox { FontSize = 18, MaxWidth = 170, VerticalAlignment = VerticalAlignment.Center };
        foreach (var f in Decisions.FilterAllCases) picker.Items.Add(Ldyn(f.RawValue()));
        picker.Bind(p =>
        {
            var i = Array.IndexOf(Decisions.FilterAllCases, engine.DecisionFilter);
            if (p.SelectedIndex != i) p.SelectedIndex = i;
        });
        picker.SelectionChanged += (_, _) =>
        {
            var i = picker.SelectedIndex;
            if (i < 0 || i >= Decisions.FilterAllCases.Length) return;
            var f = Decisions.FilterAllCases[i];
            if (f == engine.DecisionFilter) return;
            engine.DecisionFilter = f;
            engine.LoadDecisions();
        };

        var count = Text(countLabel, 15, tone: D.Secondary);
        var exportButton = PlainBtn(Icon("square.and.arrow.up", 18, D.Accent), export)
            .Tip(L("Export every photograph's findings as CSV or JSON (Ctrl+E)"));
        Avalonia.Automation.AutomationProperties.SetName(exportButton, L("Export findings"));
        Avalonia.Automation.AutomationProperties.SetName(picker, L("Show"));
        exportButton.VerticalAlignment = VerticalAlignment.Center;

        var bar = HStack(D.Space.S, picker, Spacer(), count, exportButton).FillW().Pad(D.Space.M, D.Space.S);

        var list = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            ItemTemplate = new FuncDataTemplate<Decisions.Row>((row, _) => row == null ? null : DecisionRow(row), supportsRecycling: false),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(D.Space.M, 4)), new Setter(ListBoxItem.MinHeightProperty, 0.0) },
        });
        var setting = false;
        int? shownSelection = null;
        list.Bind(l =>
        {
            var rows = engine.DecisionRows;
            var fresh = !ReferenceEquals(l.ItemsSource, rows);
            if (!fresh && shownSelection == engine.DecisionSelection) return;
            setting = true;
            try
            {
                if (fresh) l.ItemsSource = rows;
                shownSelection = engine.DecisionSelection;
                // A selection outside the filtered list is kept; the list then shows none.
                var at = shownSelection is { } id ? rows.FindIndex(r => r.Id == id) : -1;
                if (l.SelectedIndex != at) l.SelectedIndex = at;
                if (at >= 0) l.ScrollIntoView(at);
            }
            finally { setting = false; }
        });
        list.SelectionChanged += (_, _) =>
        {
            if (setting || list.SelectedItem is not Decisions.Row r || r.Id == engine.DecisionSelection) return;
            engine.DecisionSelection = r.Id;
            shownSelection = r.Id;
            Ui.Invalidate();
        };

        var middle = Switch(() => (engine.DecisionRows.Count == 0, engine.DecisionFilter), k => k.Item1
            ? NarrowEmptyState("checkmark.circle", L("Nothing here"), emptyMessage(k.Item2))
            : list);

        var left = Docked(new[] { bar, Divider() }, middle);

        // MARK: the detail

        // The chain is read from the catalog (a handful of queries), so it is loaded
        // once per selection — and again when an analysis or a re-resolve has finished.
        var detail = Switch(() => (engine.DecisionSelection, engine.Progress.Running, engine.Progress.Stage), k =>
        {
            if (k.Item1 is { } id && engine.Asset(id) is { } a)
                return DecisionDetail(a, Decisions.Explain(a, engine.Params));
            return EmptyState("sidebar.right", L("Select a photograph"),
                L("See each fact about it, where it came from, and what every copy of it claims."));
        });

        // dev aid: select the next photograph in the list (PM_SHOT_DO=decisions.next)
        DevActions["decisions.next"] = () =>
        {
            var rows = engine.DecisionRows;
            var at = rows.FindIndex(r => r.Id == engine.DecisionSelection);
            if (rows.Count > 0) engine.DecisionSelection = rows[(at + 1) % rows.Count].Id;
        };

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition(280, GridUnitType.Pixel) { MinWidth = 250, MaxWidth = 340 });
        split.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        split.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 380 });
        var splitter = new GridSplitter { Width = 5, ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        var line = VDivider(); line.HorizontalAlignment = HorizontalAlignment.Center; line.IsHitTestVisible = false;
        Grid.SetColumn(left, 0); Grid.SetColumn(splitter, 1); Grid.SetColumn(line, 1); Grid.SetColumn(detail, 2);
        split.Children.Add(left); split.Children.Add(splitter); split.Children.Add(line); split.Children.Add(detail);
        return split;
    });

    /// `EmptyState` for a narrow column: the same pieces, the message as wide as the column allows.
    private static Control NarrowEmptyState(string icon, string title, string message)
    {
        var disc = new Panel { Width = 104, Height = 104 };
        disc.Children.Add(new Ellipse { [!Shape.FillProperty] = D.Res(D.Track) });
        disc.Children.Add(Icons.Make(icon, 42, D.Secondary, 1.5).Center());
        var msg = Text(message, 18, tone: D.Secondary).Wrap().Centered().MaxW(420);
        var col = VStack(D.Space.L, disc, VStack(D.Space.Xs, Text(title, 26, FontWeight.SemiBold).Wrap().Centered(), msg));
        col.VerticalAlignment = VerticalAlignment.Center;
        col.Margin = new Thickness(D.Space.L);
        return new Panel { Children = { col } }.FillW().FillH();
    }

    public static Control DecisionRow(Decisions.Row row)
    {
        // Only what was worked out. What was read needs no flag.
        var flags = new List<string>();
        if (row.TimeSource.StartsWith("mtime", StringComparison.Ordinal)) flags.Add(L("date"));
        if (row.ZoneSource == "none") flags.Add(L("no zone"));
        else if (row.ZoneSource == "you chose it") flags.Add(L("zone: you"));
        else if (row.ZoneSource != "tag") flags.Add(L("zone"));
        if (row.PlaceSource != "measured" && row.PlaceSource != "none") flags.Add(L("place"));

        return HStack(D.Space.M,
            Thumb(row.Path, 40),
            VStack(Align.Start, 3,
                HStack(D.Space.S,
                    // one line in a narrow list
                    ShrinkToFit(Text(row.LocalTime is { } t ? Pretty(t) : L("Undated"), 22, FontWeight.Medium), 0.75).Grow(),
                    row.Copies > 1 ? Badge($"×{row.Copies}") : null).FillW(),
                flags.Count > 0 ? HStack(4, flags.Select(f => (Control?)SourcePill(f, inferred: true)).ToArray()) : null
            ).Grow()
        ).FillW().Pad(0, 2);
    }

    public static Control DecisionDetail(Decisions.Asset asset, List<Decisions.Step> steps)
    {
        var canonical = asset.Canonical;
        var show = canonical?.Path is { } p
            ? PlainBtn(IconLabel(L("Show in File Explorer"), "arrow.up.forward.square", 15, D.Accent), () => Platform.Reveal(p))
            : null;

        var r = asset.Resolution;
        var content = VStack(Align.Stretch, D.Space.L,
            HStack(Align.Start, D.Space.L,
                Thumb(canonical?.Path ?? "", 120),
                VStack(Align.Start, D.Space.Xs,
                    Text(canonical?.Name ?? "—", 26, FontWeight.SemiBold).Lines(2).FillW(),
                    Text(asset.Files.Count == 1 ? L("One file") : L($"{asset.Files.Count} copies"), 18, tone: D.Secondary),
                    show).Grow()).FillW(),

            SectionLabel(L("How each fact was decided")).Left(),
            VStack(Align.Stretch, D.Space.S, steps.Select(s => (Control?)StepCard(s)).ToArray()),

            r != null && r.Lat != null && Resolver.ReadPlace(r.PlaceSource) ? RuleMaker(asset) : null,

            SectionLabel(L("What each copy claims")).Left(),
            VStack(Align.Stretch, D.Space.S, asset.Files.Select(f => (Control?)ClaimCard(f)).ToArray()),
            Text(L("A dash means the file says nothing. PhotoMerge never fills a gap in the file itself — these are exactly the values it found."), 15, tone: D.Secondary).Wrap()
        ).Pad(20);
        return Scroll(content);
    }

    public static Control StepCard(Decisions.Step step)
    {
        var tint = step.Provenance switch
        {
            Decisions.Provenance.Read => D.Secondary,
            Decisions.Provenance.Inferred => D.Attention,
            Decisions.Provenance.Chosen => D.Keep,
            _ => D.Tertiary,
        };
        var label = step.Provenance switch
        {
            Decisions.Provenance.Read => L("READ"),
            Decisions.Provenance.Inferred => L("ESTIMATED"),
            Decisions.Provenance.Chosen => L("YOUR CHOICE"),
            _ => L("UNKNOWN"),
        };
        // the topic is shown in the language chosen, so it is compared in it too
        var icon = step.Topic == L("Identity") ? "square.on.square"
                 : step.Topic == L("When") ? "clock"
                 : step.Topic == L("Timezone") ? "globe"
                 : "mappin.and.ellipse";

        var answer = ShrinkToFit(Text(step.Answer, 22, FontWeight.Medium), 0.8).Tip(step.Answer);
        var status = Text(label, 18, FontWeight.SemiBold, tint);
        status.LetterSpacing = 0.4;
        var row = HStack(Align.Start, D.Space.M,
            Icon(icon, 24, tint).Pad(0, 1, 0, 0),
            VStack(Align.Stretch, 4,
                HStack(Align.Start, D.Space.S,
                    // "Timezone" broke in two at 64
                    Text(step.Topic, 15, FontWeight.SemiBold, D.Secondary).Truncate().W(TopicWidth).Pad(0, 6, 0, 0),
                    // the answer and its label side by side where they fit; in a narrow
                    // pane the label goes under it (the date was cut to "15 D…")
                    new SideOrUnder { Children = { answer, status } }.Grow()).FillW(),
                // under the answer: the topic's 80 and the gap
                Text(step.Why, 18, tone: D.Secondary).Wrap().Pad(TopicWidth + D.Space.S, 0, 0, 0)
            ).Grow()).FillW();

        // a thin rule in the provenance colour: scannable down the column
        var rule = new Border
        {
            Width = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 8),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch,
            [!Border.BackgroundProperty] = D.Res(tint),
        };
        return new Panel { Children = { Box(row, D.Track, radius: D.Radius.Card, pad: new Thickness(D.Space.M)), rule } }.FillW();
    }

    private const double TopicWidth = 80;

    /// SwiftUI's `.minimumScaleFactor`: a one-line text that does not fit is drawn
    /// smaller, down to `min` of its size, and cut short only below that.
    private static Control ShrinkToFit(TextBlock text, double min) => new ShrinkBox(min) { Child = text.Truncate() };

    private sealed class ShrinkBox : Decorator
    {
        private readonly double min;
        private double scale = 1;
        public ShrinkBox(double min) { this.min = min; ClipToBounds = true; }

        protected override Size MeasureOverride(Size available)
        {
            if (Child is not { } c) return default;
            c.Measure(Size.Infinity);
            var natural = c.DesiredSize;
            scale = double.IsInfinity(available.Width) || natural.Width <= available.Width || natural.Width <= 0
                ? 1 : Math.Max(min, available.Width / natural.Width);
            if (!double.IsInfinity(available.Width)) c.Measure(new Size(available.Width / scale, double.PositiveInfinity));
            c.RenderTransformOrigin = RelativePoint.TopLeft;
            c.RenderTransform = scale == 1 ? null : new ScaleTransform(scale, scale);
            return new Size(c.DesiredSize.Width * scale, c.DesiredSize.Height * scale);
        }

        protected override Size ArrangeOverride(Size final)
        {
            Child?.Arrange(new Rect(0, 0, final.Width / scale, final.Height / scale));
            return final;
        }
    }

    /// SwiftUI's `ViewThatFits` over "answer · spacer · status" and "answer over status":
    /// side by side when both fit at their full size, otherwise the status goes under.
    private sealed class SideOrUnder : Panel
    {
        private bool stacked;

        protected override Size MeasureOverride(Size available)
        {
            if (Children.Count < 2) return default;
            Control a = Children[0], b = Children[1];
            a.Measure(Size.Infinity); b.Measure(Size.Infinity);
            var side = a.DesiredSize.Width + D.Space.S + b.DesiredSize.Width;
            stacked = !double.IsInfinity(available.Width) && side > available.Width;
            if (!stacked)
                return new Size(double.IsInfinity(available.Width) ? side : available.Width, Math.Max(a.DesiredSize.Height, b.DesiredSize.Height));
            a.Measure(new Size(available.Width, double.PositiveInfinity));
            b.Measure(new Size(available.Width, double.PositiveInfinity));
            return new Size(available.Width, a.DesiredSize.Height + 2 + b.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            if (Children.Count < 2) return final;
            Control a = Children[0], b = Children[1];
            if (stacked)
            {
                a.Arrange(new Rect(0, 0, Math.Min(a.DesiredSize.Width, final.Width), a.DesiredSize.Height));
                b.Arrange(new Rect(0, a.DesiredSize.Height + 2, Math.Min(b.DesiredSize.Width, final.Width), b.DesiredSize.Height));
            }
            else
            {
                // on one line, the two sit on a common bottom, near enough their baseline
                var h = Math.Max(a.DesiredSize.Height, b.DesiredSize.Height);
                a.Arrange(new Rect(0, h - a.DesiredSize.Height, a.DesiredSize.Width, a.DesiredSize.Height));
                b.Arrange(new Rect(final.Width - b.DesiredSize.Width, h - b.DesiredSize.Height - 1, b.DesiredSize.Width, b.DesiredSize.Height));
            }
            return final;
        }
    }

    /// What one copy says about itself, verbatim. Cards rather than a table: five
    /// fixed columns forced the pane wider than the window and pushed the sidebar off.
    public static Control ClaimCard(Decisions.FileClaim file)
    {
        Control field(string label, string? value) =>
            HStack(Align.End, 6,
                Text(label, 18, FontWeight.SemiBold, D.Tertiary).W(92),
                Text(value ?? "—", 20, tone: value == null ? D.Tertiary : D.Primary).Truncate().Grow().Tip(value)
            ).FillW();

        var grid = new Grid { ColumnSpacing = D.Space.M, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        void gridRow(Control a, Control b)
        {
            var at = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(a, at); Grid.SetColumn(a, 0); Grid.SetRow(b, at); Grid.SetColumn(b, 1);
            grid.Children.Add(a); grid.Children.Add(b);
        }

        gridRow(field(L("Captured"), file.CapturedAt is { } c ? Pretty(c) : null),
                field(L("Offset"), file.UtcOffset));
        gridRow(field(L("GPS"), file.Lat is { } la ? PrettyPlace(la, file.Lon ?? 0) + (Gazetteer.Describe(la, file.Lon ?? 0) is { } d ? " · " + d : "") : null),
                field(L("Camera"), file.Model));
        if (file.UtcInstant != null || file.NameClock != null || file.Sidecar != null || file.Album != null)
        {
            gridRow(field(L("Instant"), file.UtcInstant is { } u ? Pretty(Resolver.WallClock(u, offset: 0)) + " UTC · " + (file.UtcSource ?? "") : null),
                    field(L("Name"), file.NameClock is { } n ? Pretty(n) + " · " + (file.NameRule ?? "") : null));
            gridRow(field(L("Sidecar"), file.Sidecar),
                    field(L("Folder"), file.Album));
        }

        return Box(VStack(Align.Stretch, D.Space.S,
            HStack(D.Space.S,
                file.Role == "canonical" ? Badge(L("KEEP"), D.Keep) : null,
                file.Role == "companion" ? Badge(L("CLIP"), D.Accent) : null,
                Text(file.Name, 21, FontWeight.Medium).Truncate(middle: true).Grow(),
                Text($"{file.Width}×{file.Height} · {ByteString(file.Bytes)}", 18, tone: D.Tertiary)).FillW(),
            grid
        ), D.Track, radius: D.Radius.Card, pad: new Thickness(D.Space.M)).FillW();
    }

    /// "Use this place for…": turn one located photograph into a rule for the ones
    /// nothing else could place — its folder, or a range of days.
    public static Control RuleMaker(Decisions.Asset asset)
    {
        var open = new State<bool>(false);
        var byFolder = new State<bool>(true);
        var today = DateTime.Now.Date;
        var from = new State<DateTime>(today);
        var to = new State<DateTime>(today);

        var folder = asset.Files.Select(f => f.Album).FirstOrDefault(a => a != null);
        var day = Resolver.DayNumber(asset.Resolution?.LocalTime);
        if (day is { } d0)
        {
            var date = DateTimeOffset.FromUnixTimeSeconds((long)d0 * 86400 + 43200).LocalDateTime.Date;
            from.Value = date; to.Value = date;
        }

        static int? dayNumber(DateTime d) =>
            Resolver.DayNumber(Fmt.F($"{d.Year:0000}:{d.Month:00}:{d.Day:00} 12:00:00"));

        Control datePicker(string label, State<DateTime> value)
        {
            var picker = new CalendarDatePicker
            {
                FontSize = 15, VerticalAlignment = VerticalAlignment.Center,
                // day, month by name, year: no doubt which is the day
                SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "d MMM yyyy",
            };
            picker.Bind(c => { if (c.SelectedDate?.Date != value.Value) c.SelectedDate = value.Value; });
            picker.SelectedDateChanged += (_, _) =>
            {
                if (picker.SelectedDate is { } chosen && chosen.Date != value.Value) value.Value = chosen.Date;
            };
            return HStack(D.Space.S, Text(label, 15), picker);
        }

        var toggle = PlainBtn(IconLabel(L("Use this place for photographs nothing else can place…"), "mappin.and.ellipse", 15, D.Accent, FontWeight.Medium),
                              () => open.Value = !open.Value);

        // dev aid: open the rule maker (PM_SHOT_DO=decisions.rule; .days for the range of days)
        DevActions["decisions.rule"] = () => open.Value = true;
        DevActions["decisions.rule.days"] = () => { open.Value = true; byFolder.Value = false; };

        Control form() => Card(VStack(Align.Stretch, D.Space.S,
            folder != null
                ? Segments(() => byFolder.Value, v => byFolder.Value = v, (true, L($"Everything in “{folder}”")), (false, L("A range of days")))
                : null,
            HStack(D.Space.M, datePicker(L("From"), from), datePicker("to", to)).Left()
                .Visible(() => folder == null || !byFolder.Value),
            Text(L("Only photographs with no place from any evidence are affected — never one with its own GPS, a sidecar, or a nearby photo to go by. Remove the rule any time in Dates & places."), 15, tone: D.Secondary).Wrap(),
            HStack(D.Space.S,
                Spacer(),
                Btn(L("Cancel"), () => open.Value = false),
                Btn(L("Add rule"), () =>
                {
                    if (folder != null && byFolder.Value) engine.AddRule(asset, folder: folder, d0: null, d1: null);
                    else engine.AddRule(asset, folder: null, d0: dayNumber(from.Value), d1: dayNumber(to.Value));
                    open.Value = false;
                }, prominent: true)
                    .Disabled(() => engine.Progress.Running || (!(folder != null && byFolder.Value) && from.Value > to.Value))
            ).FillW()));

        return VStack(Align.Stretch, D.Space.S,
            toggle.Left(),
            If(() => open.Value, form));
    }
}
