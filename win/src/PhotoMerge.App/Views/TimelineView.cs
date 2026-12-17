using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

public static partial class Views
{
    // MARK: - dates & places

    public static Control TimelineView()
    {
        Engine.StatsState s() => engine.Stats;

        Control content()
        {
            var coverage = HStack(Align.Stretch, D.Space.M,
                CoverageCard(L("Dated"), () => s().Dated, () => s().Assets,
                    () => s().GuessedTime > 0 ? L($"{s().GuessedTime} from the file's timestamp only") : L("all read from the photograph")).Grow(),
                CoverageCard(L("Timezone"), () => s().Zoned, () => s().Assets,
                    () => L("a date without a zone cannot be ordered against another zone")).Grow(),
                CoverageCard(L("Located"), () => s().Located, () => s().Assets,
                    () => s().InferredPlace > 0 ? L($"{s().InferredPlace} inferred from the same day") : L("all measured")).Grow()).FillW();

            var overTime = VStack(Align.Stretch, D.Space.L,
                SectionLabel(L("Over time")).Left(),
                Card(TimelineChart(() => engine.Months))).Visible(() => engine.Months.Count > 1);

            var settled = VStack(Align.Stretch, D.Space.L,
                HStack(D.Space.S,
                    SectionLabel(L("Settled by you")),
                    Badge(() => engine.SettledDays.Count == 1 ? "1 DAY" : L($"{engine.SettledDays.Count} DAYS"), D.Keep)).Left(),
                Card(ForEach(() => engine.SettledDays, d => d.Day, d =>
                    HStack(D.Space.S,
                        Text(d.Label, 18),
                        Text(d.Offset, 21, tone: D.Keep).Mono(),
                        Text(L($"{d.Photographs} photograph{(d.Photographs == 1 ? "" : "s")}"), 15, tone: D.Tertiary),
                        Spacer(),
                        Btn(L("Take it back"), () => engine.Choose(d.Day, null))).FillW(),
                    new Flex { Spacing = D.Space.S })),
                Text(L("Your choices live in PhotoMerge's own catalog. Your photographs are untouched either way."), 15, tone: D.Secondary).Wrap()
            ).Visible(() => engine.SettledDays.Count > 0);

            var rules = VStack(Align.Stretch, D.Space.L,
                SectionLabel(L("Your place rules")).Left(),
                Card(VStack(Align.Stretch, D.Space.S,
                    ForEach(() => engine.PlaceRules, r => r.Id, rule =>
                        HStack(D.Space.S,
                            Icon("mappin.and.ellipse", 20, D.Keep),
                            Text(rule.Label, 18),
                            Text(PlaceLabel(rule.Lat, rule.Lon), 15, tone: D.Tertiary),
                            Spacer(),
                            Btn(L("Remove"), () => engine.DeleteRule(rule.Id)).Disabled(() => engine.Progress.Running)).FillW(),
                        new Flex { Spacing = D.Space.S }),
                    Text(L("Used only for photographs no evidence could place. Add one from any located photograph in Decisions."), 15, tone: D.Secondary).Wrap()))
            ).Visible(() => engine.PlaceRules.Count > 0);

            var breakdown = Card(ForEach(() => engine.PlaceBreakdown, r => r.Source, row =>
                HStack(D.Space.S,
                    SourcePill(row.Source, IsInferred(row.Source)),
                    Spacer(),
                    Text($"{row.Count}", 18)).FillW(),
                new Flex { Spacing = D.Space.S }));

            return Scroll(VStack(Align.Stretch, D.Space.L,
                SectionLabel(L("Coverage")).Left(),
                coverage,
                overTime,
                If(() => engine.Audit.Count > 0 || engine.Corrected > 0, ChecksSection),
                If(() => engine.Ballots.Count > 0, BallotsSection),
                settled,
                rules,
                SectionLabel(L("How places were decided")).Left(),
                breakdown,
                Text(L("Anything not read straight off the photograph is shown in orange, here and everywhere else. A guess that looks like a measurement is worse than a gap."), 15, tone: D.Secondary).Wrap()
            ).Pad(20));
        }

        return If(() => engine.Stats.Assets == 0,
            () => EmptyState("calendar.badge.clock", L("Nothing analysed yet"),
                             L("Once a folder has been analysed, this is where the dates and places end up — and how each one was arrived at.")),
            content).FillW().FillH();
    }

    /// The rows of one contradiction ("+08:00 → +09:00"), most numerous first.
    private sealed class AuditGroup
    {
        public string Key = "";
        public List<Engine.AuditRow> Rows = new();
    }

    /// Contradictions in the result: photographs whose timezone disagrees with where
    /// and when they were taken. The instant is kept; only the zone — and so the local
    /// clock — would change, and only if you say so.
    public static Control ChecksSection()
    {
        var open = new State<string?>(null);

        // Grouped once per audit, not per refresh: the engine replaces the list when it changes.
        List<Engine.AuditRow>? groupedFrom = null;
        var grouped = new List<AuditGroup>();
        List<AuditGroup> groups()
        {
            if (ReferenceEquals(groupedFrom, engine.Audit)) return grouped;
            groupedFrom = engine.Audit;
            grouped = engine.Audit
                .GroupBy(r => $"{r.Finding.Offset} → {r.Finding.Expected}")
                .Select(g => new AuditGroup { Key = g.Key, Rows = g.OrderBy(r => r.Before, StringComparer.Ordinal).ToList() })
                .OrderByDescending(g => g.Rows.Count)
                .ToList();
            return grouped;
        }

        // **bold** as the Mac's LocalizedStringKey shows it, in either language
        var explain = Markdown(L("These photographs record a time zone that cannot be right: the clocks where they were taken showed another, or the photographs around them say otherwise. Two things could be wrong, and only you know which. **Correct** treats the moment as right and moves the clock shown — for a photo whose time was converted under the wrong zone. **Keep the clock** treats the clock as right and moves the moment — for a camera that showed local time while the import stamped its home zone; the times you see stay as they are. Look at a few before pressing either for a whole group. Your files are not changed; a clean library carries the correction."), 15, D.Secondary);
        explain.LineSpacing = 0;

        Control groupCard(AuditGroup g)
        {
            var n = g.Rows.Count;
            var expected = g.Rows[0].Finding.Expected;
            DevActions["checks-open"] = () => open.Value = open.Value == g.Key ? null : g.Key;
            return Card(VStack(Align.Stretch, D.Space.S,
                HStack(D.Space.S,
                    Text(g.Key, 22, FontWeight.SemiBold).Mono(),
                    Text(L($"{n} photograph{(n == 1 ? "" : "s")}"), 15, tone: D.Secondary),
                    Spacer(),
                    Btn(L("Keep the clock"), () => engine.Correct(g.Rows, keepClock: true))
                        .Disabled(() => engine.Progress.Running)
                        .Tip(L($"The clock shown was right; only the zone was wrong. Sets {expected} and leaves every time as it reads.")),
                    Btn(n == 1 ? L("Correct it") : L($"Correct all {n}"), () => engine.Correct(g.Rows), prominent: true)
                        .Disabled(() => engine.Progress.Running)
                        .Tip(L($"The moment was right; the clock shown was not. Moves each clock to {expected}."))).FillW(),
                ForEach(() => g.Rows.Take(open.Value == g.Key ? n : 2), r => r.Id, AuditRowView, new Flex { Spacing = D.Space.S }),
                n > 2
                    ? LinkBtn(() => open.Value == g.Key ? L("Show fewer") : L($"Review all {n} one by one"),
                              () => open.Value = open.Value == g.Key ? null : g.Key).Left()
                    : null));
        }

        return VStack(Align.Stretch, D.Space.S,
            HStack(D.Space.S,
                SectionLabel(L("Checks")),
                Badge(() => L($"{engine.Audit.Count} CONTRADICTIONS"), D.Attention).Visible(() => engine.Audit.Count > 0),
                Spacer(),
                Text(() => L($"{engine.Corrected} corrected by you"), 15, tone: D.Keep).Visible(() => engine.Corrected > 0),
                Btn(L("Undo corrections"), () => engine.UndoCorrections())
                    .Disabled(() => engine.Progress.Running).Visible(() => engine.Corrected > 0)).FillW(),
            explain.Visible(() => engine.Audit.Count > 0),
            ForEach(groups, g => g.Key, groupCard, new Flex { Spacing = D.Space.S }));
    }

    public static Control AuditRowView(Engine.AuditRow row)
    {
        var before = Text(Pretty(row.Before), 21, tone: D.Secondary);
        before.TextDecorations = TextDecorations.Strikethrough;
        // In a narrow window the badge goes under the times rather than under the buttons.
        var times = new WrapPanel { Orientation = Orientation.Horizontal };
        times.Children.Add(HStack(6, before, Icon("arrow.right", 15, D.Tertiary), Text(Pretty(row.After), 21, tone: D.Keep)).Pad(0, 0, 6, 0));
        if (Prefix10(row.Before) != Prefix10(row.After))
        {
            var badge = Badge(L("DIFFERENT DAY"), D.Attention);
            badge.VerticalAlignment = VerticalAlignment.Center;
            times.Children.Add(badge);
        }
        return HStack(D.Space.M,
            Thumb(row.Path, 40),
            VStack(Align.Start, 2,
                times,
                Text(row.Finding.Note, 15, tone: D.Tertiary).Wrap()).Grow(),
            LinkBtn(L("Why?"), () => engine.Inspect(row.Finding.ClusterID)),
            Btn(L("Correct"), () => engine.Correct(new[] { row })).Disabled(() => engine.Progress.Running)).FillW();
    }

    private static string Prefix10(string s) => s.Length > 10 ? s[..10] : s;

    /// Days whose timezone the evidence cannot settle, each with its ballot.
    public static Control BallotsSection() =>
        VStack(Align.Stretch, D.Space.L,
            HStack(D.Space.S,
                SectionLabel(L("Which time zone was each day?")),
                Badge(() => engine.Ballots.Count == 1 ? "1 DAY" : L($"{engine.Ballots.Count} DAYS"), D.Attention)).Left(),
            Text(L("These days carry a clock but no timezone, so their times cannot be ordered against photographs from anywhere else. The app will not guess one. Below is what each day's own evidence implies — choose, or leave it blank."), 15, tone: D.Secondary).Wrap(),
            ForEach(() => engine.Ballots, b => b.Day, BallotCard, new Flex { Spacing = D.Space.L }));

    /// One day's ballot. The point of this view is the *evidence*, not the ranking:
    /// a person can only sensibly choose a timezone if they can see why each one is
    /// on the list (PLAN §3, the trust ladder — understand before you tune).
    public static Control BallotCard(Resolver.DayBallot ballot)
    {
        var showWorking = new State<bool>(false);
        var b = ballot.Ballot;

        DevActions["ballot-evidence"] = () => showWorking.Value = !showWorking.Value;
        if (b.Ranked.Count > 0) DevActions["ballot-choose"] = () => engine.Choose(ballot.Day, b.Ranked[0].OffsetString);

        var candidates = VStack(Align.Stretch, D.Space.Xs);
        for (var i = 0; i < b.Ranked.Count; i++)
        {
            var cand = b.Ranked[i];
            candidates.Children.Add(CandidateRow(cand, i == 0 && !b.Indistinguishable, () => showWorking.Value,
                                                 () => engine.Choose(ballot.Day, cand.OffsetString)));
        }

        // A DisclosureGroup only takes a click on its chevron, which is a
        // 12-point target for the one control that explains the whole card.
        var disclose = PlainBtn(
            HStack(D.Space.Xs,
                Switch(() => showWorking.Value, on => Icon(on ? "chevron.down" : "chevron.right", 16, D.Secondary, 2.4)),
                Text(() => showWorking.Value ? L("Evidence") : L("What is this based on?"), 15, FontWeight.Medium, D.Secondary)),
            () => showWorking.Value = !showWorking.Value);
        disclose.HorizontalContentAlignment = HorizontalAlignment.Left;

        var working = VStack(Align.Stretch, D.Space.Xs);
        foreach (var line in b.Signals)
            working.Children.Add(Text("• " + line, 20, tone: D.Secondary).Wrap());
        working.Children.Add(
            Text(L("Signals are scored separately and averaged with equal weight, never blended into one confident number. Back-tested on days whose zone is known: when this ballot commits to an answer it is right 97% of the time, and the truth is among the three offered 95% of the time."), 18, tone: D.Tertiary)
                .Wrap().Pad(0, 2, 0, 0));

        return Card(VStack(Align.Stretch, D.Space.M,
            HStack(D.Space.S,
                Text(ballot.DateLabel, 22, FontWeight.SemiBold),
                Text(L($"{ballot.Photographs} photograph{(ballot.Photographs == 1 ? "" : "s")}"), 15, tone: D.Secondary),
                Spacer(),
                b.Indistinguishable ? Badge(L("UNSURE"), D.Attention) : null).FillW(),
            b.Indistinguishable && b.Ranked.Count > 1
                ? Text(L($"The evidence cannot separate {b.Ranked[0].OffsetString} from {b.Ranked[1].OffsetString}. Both are offered; neither is recommended."), 15, tone: D.Attention).Wrap()
                : null,
            candidates,
            disclose.FillW(),
            working.Visible(() => showWorking.Value)));
    }

    public static Control CandidateRow(Ballot.Candidate candidate, bool leading, Func<bool> showWorking, Action choose)
    {
        static string Pct(double v) => Math.Round(v * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

        var score = double.IsNaN(candidate.Score) ? 0 : Math.Clamp(candidate.Score, 0, 1);
        var bar = new Grid { Height = 5, ColumnDefinitions = new ColumnDefinitions { new(score, GridUnitType.Star), new(1 - score, GridUnitType.Star) } };
        var track = new Border { CornerRadius = new CornerRadius(2.5), [!Border.BackgroundProperty] = D.Res(D.Quaternary) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), [!Border.BackgroundProperty] = D.Res(leading ? D.Keep : D.Attention) });

        var percent = Text(Pct(candidate.Score), 18, tone: D.Tertiary).Mono().W(48);
        percent.TextAlignment = TextAlignment.Right;

        // Per-signal, never a blended number: the reason this offset is here.
        // With one signal the breakdown only repeats the total, so it is hidden.
        Control? perSignal = null;
        if (candidate.PerSignal.Count > 1)
        {
            var line = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(86, 0, 0, 0) };
            foreach (var (name, value) in candidate.PerSignal)
                line.Children.Add(Text(L($"{name} {Pct(value)}"), 16, tone: D.Tertiary).Pad(0, 0, D.Space.M, 0));
            perSignal = line.Visible(showWorking);
        }

        return VStack(Align.Stretch, 3,
            HStack(D.Space.S,
                Text(candidate.OffsetString, 22, leading ? FontWeight.SemiBold : FontWeight.Normal).Mono().W(78),
                bar.Grow(),
                percent,
                Btn(L("Use this"), choose, prominent: leading)).FillW(),
            perSignal);
    }

    public static Control CoverageCard(string title, Func<int> have, Func<int> total, Func<string> note) =>
        Card(HStack(D.Space.L,
            Ring(() => total() > 0 ? (double)have() / total() : 0),
            VStack(Align.Start, 3,
                Text(title, 20, FontWeight.SemiBold).Truncate(),   // "Timezone" broke in two
                Text(() => L($"{Num(have())} of {Num(total())}"), 16, tone: D.Secondary).Truncate(),
                Text(note, 15, tone: D.Tertiary).Wrap()).Grow()).FillW());

    // MARK: - the chart

    /// Photographs per month, split by how their time and timezone were known. Blue and
    /// orange are the reference palette's first two categorical slots, validated for
    /// colour-vision deficiency in light and dark (ΔE 24.7 protan, 33.6 normal); grey is
    /// not a category but absence — "no timezone".
    public static Control TimelineChart(Func<List<Engine.MonthRow>> months)
    {
        var hovered = new State<Engine.MonthRow?>(null);

        static string label(string m)
        {
            string[] names = { "", L("Jan"), L("Feb"), L("Mar"), L("Apr"), L("May"), L("Jun"), L("Jul"), L("Aug"), L("Sep"), L("Oct"), L("Nov"), L("Dec") };
            var i = Fmt.ParseInt(m.Length >= 2 ? m[^2..] : "") ?? 0;
            return L($"{(i >= 1 && i <= 12 ? names[i] : "?")} {(m.Length >= 4 ? m[..4] : m)}");
        }

        Control legend(string text, Func<bool, Color> color)
        {
            var swatch = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2) };
            void paint() => swatch.Background = new SolidColorBrush(color(swatch.ActualThemeVariant == ThemeVariant.Dark));
            swatch.ActualThemeVariantChanged += (_, _) => paint();
            swatch.AttachedToVisualTree += (_, _) => paint();
            paint();
            return HStack(5, swatch, Text(text, 15, tone: D.Secondary));
        }

        var readout = Text(() => hovered.Value is { } m
                ? L($"{label(m.Month)} · {m.Total} — {m.Read} read, {m.Worked} estimated, {m.Unknown} no zone")
                : L("Hover a month"), 15)
            .Tone(() => hovered.Value != null ? D.Secondary : D.Tertiary).Truncate();
        readout.TextAlignment = TextAlignment.Right;

        var chart = new TimelineChartControl { Height = 150 };
        chart.Hover = m => hovered.Value = m;
        chart.Bind(c => c.Months = months());
        AutomationProperties.SetName(chart, L("Photographs per month, by how their time was known"));

        return VStack(Align.Stretch, D.Space.S,
            HStack(D.Space.L,
                legend(L("Read from the file"), TimelineChartControl.Read),
                legend(L("Estimated"), TimelineChartControl.Worked),
                legend(L("No timezone"), TimelineChartControl.Unknown),
                readout.Grow()).FillW(),
            chart);
    }
}

/// The bars of `Views.TimelineChart`: one stacked bar per month on a time axis, a
/// year under each January, three or so counts up the side.
public sealed class TimelineChartControl : Control
{
    /// One colour, two appearances: dark mode gets its own validated step, not a flip.
    public static Color Read(bool dark) => Color.FromUInt32(dark ? 0xff3987e5 : 0xff2a78d6);
    public static Color Worked(bool dark) => Color.FromUInt32(dark ? 0xffd95926 : 0xffeb6834);
    public static Color Unknown(bool dark) => Color.FromUInt32(dark ? 0xff5c5b57 : 0xffc9c8c3);

    private List<Engine.MonthRow> months = new();
    private Engine.MonthRow? hovered;

    /// Told which month the pointer is over (null when over none).
    public Action<Engine.MonthRow?>? Hover;

    public List<Engine.MonthRow> Months
    {
        get => months;
        set
        {
            if (ReferenceEquals(months, value)) return;
            months = value;
            if (hovered != null) { hovered = null; Hover?.Invoke(null); }
            InvalidateVisual();
        }
    }

    public TimelineChartControl()
    {
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ClipToBounds = true;
    }

    private const double AxisHeight = 22;      // the year labels
    private const double TopInset = 8;         // room for the top count's label

    private static int Index(Engine.MonthRow m) => m.Year * 12 + (Math.Clamp(m.MonthNumber, 1, 12) - 1);

    private FormattedText Label(string s, IBrush brush) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this)), 13, brush);

    /// A round step that puts about three lines up the side.
    private static int Step(int max)
    {
        var raw = Math.Max(1.0, max / 3.0);
        var pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var k in new[] { 1.0, 2.0, 5.0, 10.0 })
            if (k * pow >= raw) return (int)Math.Max(1, k * pow);
        return (int)Math.Max(1, 10 * pow);
    }

    /// Where the bars go: the plot's rectangle, the first month's index, and one month's width.
    private (Rect Plot, int First, int Slots, double Slot, int Top, int Step)? Layout()
    {
        if (months.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return null;
        var first = months.Min(Index);
        var slots = months.Max(Index) - first + 1;
        var max = Math.Max(1, months.Max(m => m.Total));
        var step = Step(max);
        var top = (int)Math.Ceiling(max / (double)step) * step;
        var gutter = Label(top.ToString("#,0", CultureInfo.InvariantCulture), Brushes.Black).Width + 8;
        var plot = new Rect(gutter, TopInset, Math.Max(1, Bounds.Width - gutter), Math.Max(1, Bounds.Height - TopInset - AxisHeight));
        return (plot, first, slots, plot.Width / slots, top, step);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Engine.MonthRow? now = null;
        if (Layout() is { } l)
        {
            var p = e.GetPosition(this);
            if (p.X >= l.Plot.X && p.X <= l.Plot.Right)
            {
                var i = l.First + Math.Clamp((int)((p.X - l.Plot.X) / l.Slot), 0, l.Slots - 1);
                now = months.FirstOrDefault(m => Index(m) == i);
            }
        }
        SetHovered(now);
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); SetHovered(null); }

    private void SetHovered(Engine.MonthRow? m)
    {
        if (ReferenceEquals(m, hovered)) return;
        hovered = m;
        Hover?.Invoke(m);
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        // the whole rectangle answers the pointer, not only the bars
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Layout() is not { } l) return;

        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var primary = (D.Brush(D.Primary) as ISolidColorBrush)?.Color ?? Colors.Gray;
        var grid = new Pen(new SolidColorBrush(primary, 0.06), 1);
        // text wears text colour, never a series or accent colour
        var text = D.Brush(D.Secondary);
        var plot = l.Plot;

        // counts up the side
        for (var v = 0; v <= l.Top; v += l.Step)
        {
            var y = Math.Round(plot.Bottom - plot.Height * v / l.Top) + 0.5;
            ctx.DrawLine(grid, new Point(plot.X, y), new Point(plot.Right, y));
            var t = Label(v.ToString("#,0", CultureInfo.InvariantCulture), text);
            ctx.DrawText(t, new Point(plot.X - 8 - t.Width, y - t.Height / 2));
        }

        // a year under each January (every few years when there are many)
        var stride = Math.Max(1, months.Count / 60);
        var firstYear = (l.First + 11) / 12;
        double lastLabelEnd = double.NegativeInfinity;
        var any = false;
        for (var year = firstYear; year * 12 < l.First + l.Slots; year += stride)
        {
            var x = Math.Round(plot.X + (year * 12 - l.First) * l.Slot) + 0.5;
            ctx.DrawLine(grid, new Point(x, plot.Y), new Point(x, plot.Bottom));
            var t = Label(year.ToString(CultureInfo.InvariantCulture), text);
            if (x + 2 < lastLabelEnd + 6 || x + 2 + t.Width > Bounds.Width) continue;
            ctx.DrawText(t, new Point(x + 2, plot.Bottom + 4));
            lastLabelEnd = x + 2 + t.Width;
            any = true;
        }
        if (!any)   // a span with no January in it still says which year it is
            ctx.DrawText(Label((l.First / 12).ToString(CultureInfo.InvariantCulture), text), new Point(plot.X + 2, plot.Bottom + 4));

        // the month under the pointer
        if (hovered != null)
        {
            var cx = plot.X + (Index(hovered) - l.First + 0.5) * l.Slot;
            ctx.FillRectangle(new SolidColorBrush(primary, 0.12), new Rect(cx - 4, plot.Y, 8, plot.Height));
        }

        // the bars: read at the bottom, then estimated, then no timezone
        var width = Math.Max(1, Math.Min(l.Slot * 0.8, 48));
        IBrush read = new SolidColorBrush(Read(dark)), worked = new SolidColorBrush(Worked(dark)), unknown = new SolidColorBrush(Unknown(dark));
        foreach (var m in months)
        {
            var x = plot.X + (Index(m) - l.First + 0.5) * l.Slot - width / 2;
            var y = plot.Bottom;
            foreach (var (count, brush) in new[] { (m.Read, read), (m.Worked, worked), (m.Unknown, unknown) })
            {
                if (count <= 0) continue;
                var h = plot.Height * count / l.Top;
                ctx.FillRectangle(brush, new Rect(x, y - h, width, h));
                y -= h;
            }
        }
    }
}
