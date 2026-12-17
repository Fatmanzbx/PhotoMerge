using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

public static partial class Views
{
    /// Every dial shows what it would do to *this* collection before it is applied,
    /// with samples ranked by weakest evidence (PLAN §8). Nothing here writes until
    /// Apply, and Apply writes only the catalog.
    public static Control DialsView() => Switch(() => engine.Stats.Assets == 0, none =>
    {
        if (none)
            return EmptyState("slider.horizontal.3", L("Nothing to tune yet"),
                L("Once a folder is analysed, each dial here previews its effect on your photographs before you apply it."));

        engine.LoadDialPreviews();

        var machine = VStack(Align.Stretch, D.Space.S,
            SectionLabel(L("This machine")).Left(),
            Card(VStack(Align.Stretch, D.Space.Xs,
                HStack(D.Space.S,
                    Text(L("Workers")),
                    Spacer(),
                    Text(L($"{engine.WorkerCount} of {Environment.ProcessorCount} logical cores"), tone: D.Secondary)).FillW(),
                Text(L("All but two of this PC's logical cores read and compare photographs; the two left free keep everything else responsive."), 15, tone: D.Secondary).Wrap())));

        var content = VStack(Align.Stretch, D.Space.L,
            MatchingDial(),
            PlaceDials(),
            machine);
        content.MaxWidth = 1150 - 40;
        content.Margin = new Thickness(20);
        content.HorizontalAlignment = HorizontalAlignment.Left;
        return Scroll(content);
    });

    // MARK: matching

    /// How alike two stills must look to be compared — with what each setting would
    /// do to this collection, tried out before it is applied. Also the Duplicates step.
    public static Control MatchingDial(bool showLabel = true)
    {
        var radius = new State<int>(engine.Radius);

        // dev aid: choose another setting without applying it (PM_SHOT_DO=dials.loose)
        DevActions["dials.loose"] = () => radius.Value = 6;

        // the sentence as markdown, so a translation keeps its emphasis
        var note = Markdown(L("A **recall** dial, not a safety dial: every candidate is still checked for a shared capture instant and against the pixels, so widening it finds more without merging more wrongly. Videos are matched separately and are unaffected."), 15, D.Secondary);
        note.LineSpacing = 0;

        Control samples(List<Clusterer.Pair> pairs)
        {
            if (pairs.Count == 0)
                return Text(radius.Value == 0 ? L("At this setting only byte- or pixel-identical files are merged.")
                                              : L("Nothing at this setting is merged or put to you by perceptual distance."), 15, tone: D.Tertiary).Wrap();
            return VStack(Align.Stretch, D.Space.S,
                Text(L("Samples — the closest calls first. Check these before trusting the setting."), 15, FontWeight.Medium, D.Secondary).Wrap(),
                Across(HStack(D.Space.M, pairs.Take(8).Select(p => (Control?)SamplePair(p)).ToArray())));
        }

        var preview = Switch(() => engine.RadiusPreview, pv => pv == null
            ? HStack(D.Space.S,
                Spinner(),
                Text(L("Trying every setting on your photographs…"), 15, tone: D.Secondary))
            : VStack(Align.Stretch, D.Space.M,
                RadiusTable(pv.Rows, () => radius.Value, () => engine.Radius),
                Switch(() => radius.Value, r => samples(pv.Samples.TryGetValue(r, out var s) ? s : new()))));

        return VStack(Align.Stretch, D.Space.S,
            showLabel ? SectionLabel(L("Matching duplicates")).Left() : null,
            Card(VStack(Align.Stretch, D.Space.M,
                Text(L("How similar two stills must look before the pixels are compared"), 22, FontWeight.SemiBold).Wrap(),
                Segments(() => radius.Value, v => radius.Value = v,
                    (0, L("Identical")), (2, L("Tight")), (4, L("Recommended")), (6, L("Loose")), (8, L("Very loose"))),
                note,
                preview,
                HStack(D.Space.S,
                    Spacer(),
                    Btn(() => radius.Value == engine.Radius ? L("Applied") : L("Apply and regroup"), () => engine.ApplyRadius(radius.Value), prominent: true)
                        .Disabled(() => radius.Value == engine.Radius || engine.Progress.Running)).FillW())));
    }

    /// A row that scrolls sideways when it is wider than its place.
    private static Control Across(Control row)
    {
        row.HorizontalAlignment = HorizontalAlignment.Left;
        row.Margin = new Thickness(0, 0, 0, D.Space.M);   // room for the scroll bar, which is drawn over the content
        return new ScrollViewer
        {
            Content = row,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    // MARK: places

    /// How far a photograph without GPS may borrow a place from its day or its
    /// neighbours, previewed on this collection. Also the Time & place step.
    public static Control PlaceDials(bool showLabel = true)
    {
        engine.PreviewPlaces();

        // dev aid: move a dial without applying it (PM_SHOT_DO=dials.slider)
        DevActions["dials.slider"] = () =>
        {
            engine.DraftParams = engine.DraftParams with { DayRadiusKM = 50, TravelMinutes = 120 };
            engine.PreviewPlaces();
        };

        // A new result is a new list of changes, whatever the counts say.
        Preview.PlaceResult? shown = null;
        var generation = 0;
        var preview = Switch(() =>
        {
            if (!ReferenceEquals(shown, engine.PlacePreview)) { shown = engine.PlacePreview; generation++; }
            return generation;
        }, _ =>
        {
            if (engine.PlacePreview is not { } pr) return null;
            return VStack(Align.Stretch, D.Space.M,
                PlaceSummary(pr, () => engine.Stats.Located, () => engine.Stats.Assets),
                pr.Changes.Count > 0
                    ? Text(L("What would change — places gained on the thinnest evidence first."), 15, FontWeight.Medium, D.Secondary).Wrap()
                    : null,
                pr.Changes.Count > 0
                    ? Across(HStack(Align.Start, D.Space.M, pr.Changes.Take(10).Select(c => (Control?)PlaceSample(c)).ToArray()))
                    : null);
        });
        preview.Visible(() => engine.PlacePreview != null);

        return VStack(Align.Stretch, D.Space.S,
            showLabel ? SectionLabel(L("Places")).Left() : null,
            Card(VStack(Align.Stretch, D.Space.M,
                DialSlider(L("Same day, same place"),
                           L("A photograph without GPS takes the day's location when every fix that day lies within"),
                           () => engine.DraftParams.DayRadiusKM,
                           v => engine.DraftParams = engine.DraftParams with { DayRadiusKM = v },
                           5, 100, 5, "km", () => engine.Params.DayRadiusKM),
                Divider(),
                DialSlider(L("Borrow a nearby fix"),
                           L("Otherwise it takes the position of the closest photograph with GPS, if that was taken within"),
                           () => engine.DraftParams.TravelMinutes,
                           v => engine.DraftParams = engine.DraftParams with { TravelMinutes = v },
                           0, 240, 15, L("min"), () => engine.Params.TravelMinutes),
                preview,
                HStack(D.Space.S,
                    Btn(L("Defaults"), () => { engine.DraftParams = new Resolver.Params(); engine.PreviewPlaces(); })
                        .Disabled(() => engine.DraftParams == new Resolver.Params()),
                    Spacer(),
                    Btn(() => engine.DraftParams == engine.Params ? L("Applied") : L("Apply"), () => engine.ApplyPlaces(), prominent: true)
                        .Disabled(() => engine.DraftParams == engine.Params || engine.Progress.Running)).FillW())));
    }

    // MARK: - pieces

    public static Control RadiusTable(List<Preview.RadiusRow> rows, Func<int> selected, Func<int> applied)
    {
        static string label(int r) => r switch
        {
            0 => L("Identical"), 2 => L("Tight"), 4 => L("Recommended"), 6 => L("Loose"), _ => L("Very loose"),
        };

        // The headings wrap when the pane is narrow; each column has room in proportion to its heading.
        var heads = new[] { L("Setting"), L("Photos merged"), L("Asked you"), L("Look-alikes rejected"), L("Burst frames kept apart"), L("Longest chain") };
        var grid = new Grid { ColumnSpacing = D.Space.L, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var i = 1; i < heads.Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(heads[i].Length, GridUnitType.Star));

        void place(Control c, int row, int column)
        {
            Grid.SetRow(c, row); Grid.SetColumn(c, column);
            c.HorizontalAlignment = column == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            c.VerticalAlignment = VerticalAlignment.Bottom;
            grid.Children.Add(c);
        }

        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var i = 0; i < heads.Length; i++)
        {
            var h = Text(heads[i], 18, FontWeight.SemiBold, D.Tertiary).Wrap();
            h.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
            place(h, 0, i);
        }

        var at = 1;
        foreach (var r in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            TextBlock cell(string s, bool attention = false) => new TextBlock { Text = s, FontSize = 21 }.Bind(t =>
            {
                var on = r.Radius == selected();
                t.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
                t[!TextBlock.ForegroundProperty] = D.Res(attention ? D.Attention : on ? D.Primary : D.Secondary);
            });
            var name = HStack(4, cell(label(r.Radius)), Badge(L("APPLIED"), D.Keep).Visible(() => r.Radius == applied()));
            name.MinWidth = 210;   // "Recommended" in semibold and its badge: the column keeps its width as the selection moves
            place(name, at, 0);
            place(cell($"{r.Duplicates}"), at, 1);
            place(cell($"{r.Variants}", attention: r.Variants > 0), at, 2);
            place(cell($"{r.Rejected}"), at, 3);
            place(cell($"{r.Bursts}"), at, 4);
            place(cell($"{r.LongestChain}"), at, 5);
            at++;
        }

        return Box(grid, D.Track, radius: D.Radius.Small, pad: new Thickness(D.Space.M)).FillW()
            .Tip(L("A longest chain that stays flat as the setting widens means every merge is still being checked. If it climbed, something would have stopped checking."));
    }

    public static Control SamplePair(Clusterer.Pair pair)
    {
        var merged = pair.OutcomeValue == Clusterer.Pair.Outcome.Merged;
        return VStack(Align.Start, 4,
            HStack(2,
                Thumb(engine.PathOfFile(pair.A) ?? "", 76),
                Thumb(engine.PathOfFile(pair.B) ?? "", 76)),
            HStack(4,
                Badge(merged ? L("MERGED") : L("ASKED YOU"), merged ? D.Keep : D.Attention),
                pair.MaeHi is { } hi ? Text(Fmt.F($"diff {hi:0.0}"), 18, tone: D.Tertiary) : null));
    }

    public static Control DialSlider(string title, string detail, Func<double> value, Action<double> set,
                                     double min, double max, double step, string unit, Func<double> applied)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true,
            SmallChange = step, LargeChange = step,
        };
        slider.Bind(s => { var v = value(); if (s.Value != v) s.Value = v; });
        slider.ValueChanged += (_, e) =>
        {
            var v = Math.Clamp(Math.Round((e.NewValue - min) / step, MidpointRounding.AwayFromZero) * step + min, min, max);
            if (v == value()) return;
            set(v);
            engine.PreviewPlaces();
            Ui.Invalidate();
        };

        return VStack(Align.Stretch, 4,
            HStack(Align.End, D.Space.S,
                Text(title, 22, FontWeight.SemiBold),
                Spacer(),
                Text(() => L($"{(int)value()} {unit}"), 22, FontWeight.SemiBold).Tone(() => value() == applied() ? D.Primary : D.Attention),
                Text(() => L($"was {(int)applied()}"), 15, tone: D.Tertiary).Pad(0, 0, 0, 3).Visible(() => value() != applied())).FillW(),
            Text(() => detail + $" {(int)value()} {unit}.", 15, tone: D.Secondary).Wrap(),
            slider);
    }

    public static Control PlaceSummary(Preview.PlaceResult result, Func<int> now, Func<int> total)
    {
        var gained = result.Changes.Count(c => c.KindValue == Preview.PlaceChange.Kind.Gained);
        var lost = result.Changes.Count(c => c.KindValue == Preview.PlaceChange.Kind.Lost);
        var moved = result.Changes.Count - gained - lost;
        return HStack(Align.Start, 22,
            Metric(() => $"{result.Located}", () => L("located"),
                   fraction: () => total() > 0 ? (double)result.Located / total() : null),
            Metric(() => $"+{gained}", () => L("gained"), () => gained > 0 ? D.Attention : null),
            Metric(() => $"−{lost}", () => L("lost")),
            Metric(() => $"{moved}", () => L("moved"), () => moved > 0 ? D.Attention : null),
            Spacer(),
            result.Changes.Count == 0
                ? Text(L("No photograph's place would change."), 15, tone: D.Tertiary).Center()
                : null
        ).FillW().Pad(0, D.Space.Xs);
    }

    public static Control PlaceSample(Preview.PlaceChange change)
    {
        var kind = change.KindValue;
        return VStack(Align.Start, 4,
            Thumb(engine.PathOfCluster(change.ClusterID) ?? "", 96),
            Badge(kind.RawValue().ToUpperInvariant(), kind == Preview.PlaceChange.Kind.Lost ? D.Secondary : D.Attention),
            Text(change.LocalTime is { } t ? Pretty(t) : "—", 18),
            Text(kind == Preview.PlaceChange.Kind.Moved ? Fmt.F($"{change.Km ?? 0:0.0} km") : change.After, 18, tone: D.Secondary).Truncate().W(96)
        ).OnTap(() => engine.Inspect(change.ClusterID)).Tip(L("Open in Decisions"));
    }
}
