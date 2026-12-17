using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static PhotoMerge.App.V;

namespace PhotoMerge.App;

public static partial class Views
{
    /// What is selected in the Fill grid, shared by the grid and the panel beside it.
    private sealed class FillSelection
    {
        public HashSet<int> Selected = new();
        public int? Anchor;
        /// Counts every change, so what is derived from the selection is worked out once per change.
        public int Version;

        private List<Manual.Row>? forRows; private int forVersion = -1;
        private List<Manual.Row> rows = new();

        public void Set(HashSet<int> selected, int? anchor) { Selected = selected; Anchor = anchor; Version++; }
        public void Clear() => Set(new HashSet<int>(), null);

        /// The selected rows that are still shown, in the grid's order.
        public List<Manual.Row> Rows(List<Manual.Row> shown)
        {
            if (!ReferenceEquals(forRows, shown) || forVersion != Version)
            {
                rows = Selected.Count == 0 ? new List<Manual.Row>() : shown.Where(r => Selected.Contains(r.Id)).ToList();
                forRows = shown; forVersion = Version;
            }
            return rows;
        }
    }

    /// One line of the grid: the list shows lines, so only those in view exist.
    private sealed record FillLine(List<Manual.Row> Cells, double Side, double Cell);

    /// A smaller button, for a toolbar or a secondary action (`.controlSize(.regular)`).
    private static Button Regular(this Button b)
    {
        b.FontSize = 15; b.Padding = new Thickness(12, 5); b.CornerRadius = new CornerRadius(8);
        return b;
    }

    /// Photographs with no date or no place, in a grid, for filling in by hand — many
    /// at once. Selection works as in File Explorer: click, Ctrl-click to toggle,
    /// Shift-click for a range.
    public static Control FillView() => Switch(() => engine.Stats.Assets == 0, none =>
    {
        if (none)
            return EmptyState("square.and.pencil", L("Nothing to fill in yet"),
                              L("After an analysis, every photograph without a date or a place gathers here, ready to be filled in many at a time."));

        var sel = new FillSelection();
        var side = new State<double>(104);
        engine.LoadFill();

        void click(int id, KeyModifiers mods)
        {
            var (s, a) = Manual.Click(sel.Selected, sel.Anchor, engine.FillRows.Select(r => r.Id).ToList(), id,
                                      command: mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta),
                                      shift: mods.HasFlag(KeyModifiers.Shift));
            sel.Set(s, a);
        }

        // MARK: toolbar

        var filter = new ComboBox
        {
            FontSize = 15, VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = Manual.FilterAllCases.Select(f => Ldyn(f.RawValue())).ToList(),
        };
        filter.Bind(c => { var i = Array.IndexOf(Manual.FilterAllCases, engine.FillFilter); if (c.SelectedIndex != i) c.SelectedIndex = i; });
        filter.SelectionChanged += (_, _) =>
        {
            var i = filter.SelectedIndex;
            if (i < 0 || Manual.FilterAllCases[i] == engine.FillFilter) return;
            sel.Clear();
            engine.SetFillFilter(Manual.FilterAllCases[i]);
            Ui.Invalidate();
        };
        var size = new Slider { Minimum = 64, Maximum = 200, Width = 70, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        size.Bind(s => { if (s.Value != side.Value) s.Value = side.Value; });
        size.ValueChanged += (_, e) => { if (e.NewValue != side.Value) side.Value = e.NewValue; };

        var shownCount = Text(() => L($"{engine.FillRows.Count} shown") + (sel.Rows(engine.FillRows).Count == 0 ? "" : L($" · {sel.Rows(engine.FillRows).Count} selected")),
                              15, tone: D.Secondary);
        var buttons = HStack(D.Space.M,
            // no Ctrl+A here: it would take Ctrl+A away from the coordinate field
            Btn(L("Select all"), () => sel.Set(engine.FillRows.Select(r => r.Id).ToHashSet(), sel.Anchor)).Regular()
                .Disabled(() => engine.FillRows.Count == 0),
            Btn(L("Select none"), sel.Clear).Regular().Disabled(() => sel.Selected.Count == 0),
            Icon("photo", 15, D.Tertiary),
            size,
            Icon("photo", 20, D.Tertiary));
        // One row where it fits; in a narrow pane the buttons go to a second row
        // (the filter was cut off at the left).
        var toolbar = new OneRowOrTwo { Children = { HStack(D.Space.M, filter, shownCount), buttons } }.Pad(D.Space.M, D.Space.S);

        // MARK: grid

        var lines = new ItemsControl
        {
            Margin = new Thickness(D.Space.M),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<FillLine>((line, _) =>
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 12) };
                if (line == null) return row;
                foreach (var r in line.Cells)
                {
                    var cell = new Border { Width = line.Cell, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
                    cell.Child = FillCell(r, line.Side, () => sel.Selected.Contains(r.Id)).Left();
                    cell.Tapped += (_, e) => { e.Handled = true; click(r.Id, e.KeyModifiers); Ui.Invalidate(); };
                    row.Children.Add(cell);
                }
                return row;
            }, supportsRecycling: false),
        };
        var scroll = Scroll(lines);
        // Lines of as many cells as fit: each at least `side` wide, at most `side + 40`, 10 apart.
        List<Manual.Row>? laidRows = null; double laidSide = 0; var laidCols = 0;
        void layout()
        {
            var width = scroll.Bounds.Width - 2 * D.Space.M;
            if (width <= 0) return;
            var s = Math.Round(side.Value);
            var cols = Math.Max(1, (int)((width + 10) / (s + 10)));
            var rows = engine.FillRows;
            if (ReferenceEquals(rows, laidRows) && s == laidSide && cols == laidCols) return;
            laidRows = rows; laidSide = s; laidCols = cols;
            var cell = Math.Max(s, Math.Min(s + 40, Math.Floor((width - 10 * (cols - 1)) / cols)));
            var list = new List<FillLine>((rows.Count + cols - 1) / cols);
            for (var i = 0; i < rows.Count; i += cols)
                list.Add(new FillLine(rows.GetRange(i, Math.Min(cols, rows.Count - i)), s, cell));
            lines.ItemsSource = list;
        }
        scroll.SizeChanged += (_, _) => layout();
        scroll.Bind(_ => layout());

        var middle = Switch(() => (engine.FillRows.Count == 0, engine.FillRows.Count == 0 ? engine.FillFilter : Manual.Filter.Attention), k =>
            !k.Item1 ? scroll
            : EmptyState("checkmark.circle", L("Nothing here"),
                         k.Item2 == Manual.Filter.Entered ? L("You have not filled in or accepted anything yet.")
                         : k.Item2 == Manual.Filter.WorkedOut ? L("No place is waiting to be accepted.")
                         : L("Every photograph has a date and a place.")));

        var left = Docked(new[]
            {
                toolbar,
                Divider(),
                TipBanner("fill-select", "rectangle.dashed",
                          L("Click a photo to select it. Ctrl-click adds or removes one; Shift-click selects a range."))
                    .Pad(D.Space.M, D.Space.S, D.Space.M, 0),
            }, middle);

        var panel = FillPanel(() => sel.Rows(engine.FillRows), sel.Clear);

        // dev aid, for a picture of a selection: the first three photographs
        DevActions["fill-select"] = () => sel.Set(engine.FillRows.Take(3).Select(r => r.Id).ToHashSet(), null);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,310") };
        split.ColumnDefinitions[0].MinWidth = 420;
        split.ColumnDefinitions[2].MinWidth = 290; split.ColumnDefinitions[2].MaxWidth = 360;
        var bar = new GridSplitter { Width = 5, ResizeDirection = GridResizeDirection.Columns, [!GridSplitter.BackgroundProperty] = D.Res(D.Hairline) };
        Grid.SetColumn(left, 0); Grid.SetColumn(bar, 1); Grid.SetColumn(panel, 2);
        split.Children.Add(left); split.Children.Add(bar); split.Children.Add(panel);
        return split;
    });

    public static Control FillCell(Manual.Row row, double side, Func<bool> selected)
    {
        var radius = side > 60 ? D.Radius.Card : D.Radius.Small;
        string caption()
        {
            if (row.WorkedOut && row.Lat is { } la && row.Lon is { } lo) return PlaceLabel(la, lo);
            if (row.LocalTime is not { } t) return L("no date");
            var d = PrettyDay(t);
            return row.NeedsDate ? L($"file date {d}") : d;
        }

        var ring = new Border { CornerRadius = new CornerRadius(radius), IsHitTestVisible = false, [!Border.BorderBrushProperty] = D.Res(D.Accent) };
        var tick = new Panel
        {
            Width = 27, Height = 27, Margin = new Thickness(5), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                new Ellipse { [!Shape.FillProperty] = D.Res(D.Accent), [!Shape.StrokeProperty] = D.Res(D.OnAccent), StrokeThickness = 1.5 },
                Icon("checkmark", 15, D.OnAccent, 3).Center(),
            },
        };
        var picture = new Panel { Width = side, Height = side, Children = { Thumb(row.Path, side, radius), ring, tick } };

        var cell = VStack(Align.Start, 4,
            picture,
            HStack(4,
                row.NeedsDate ? Icon("calendar.badge.exclamationmark", 18, D.Attention) : null,
                row.NeedsPlace ? Icon("mappin.slash", 18, D.Attention) : null,
                row.WorkedOut ? Icon("wand.and.stars", 18, D.Attention) : null,
                row.Entered ? Icon("pencil", 18, D.Keep) : null,
                Text(caption(), 18, tone: D.Secondary).Truncate().Grow()).W(side));
        return cell.Bind(c =>
        {
            var on = selected();
            ring.BorderThickness = new Thickness(on ? 3 : 0);
            tick.IsVisible = on;
            c.Opacity = on ? 1 : 0.92;
        });
    }

    /// The batch editor: what is selected, and what to give it.
    public static Control FillPanel(Func<List<Manual.Row>> rows, Action clearSelection)
    {
        var setDay = new State<bool>(true);
        var day = DateTime.Today;
        var setPlace = new State<bool>(true);
        var placeText = new State<string>("");

        Gazetteer.Place? picked = null;
        // Coordinates typed, or a place chosen from the suggestions. Worked out when the
        // text changes, not on every refresh: a search reads 34,000 names.
        (double Lat, double Lon)? parsed = null;
        var suggestions = new List<Gazetteer.Place>();
        void read()
        {
            var text = placeText.Value;
            var typed = Manual.Coordinate(text);
            parsed = picked is { } p && text == p.FullLabel ? (p.Lat, p.Lon) : typed;
            suggestions = typed != null || picked?.FullLabel == text ? new List<Gazetteer.Place>() : Gazetteer.Search(text, limit: 6);
        }
        void setText(string text) { placeText.Value = text; read(); }

        int count() => rows().Count;
        bool placeReady() => !setPlace.Value || parsed != null;
        bool anything() => (setDay.Value || setPlace.Value) && placeReady() && count() > 0;
        List<int> ids() => rows().Select(r => r.Id).ToList();
        static string coordinates(double lat, double lon) => Fmt.F($"{lat:0.00000}, {lon:0.00000}");

        if (engine.RecentPlaces.Count > 0) setText(coordinates(engine.RecentPlaces[0].Lat, engine.RecentPlaces[0].Lon));

        // MARK: header

        var header = VStack(Align.Stretch, 4,
            Text(() => count() == 0 ? L("Nothing selected") : L($"{count()} selected"), 26, FontWeight.SemiBold),
            Text(() =>
            {
                var r = rows();
                int nd = r.Count(x => x.NeedsDate), np = r.Count(x => x.NeedsPlace), nw = r.Count(x => x.WorkedOut);
                return string.Join(" · ", new[] { nd > 0 ? L($"{nd} without a date") : null, np > 0 ? L($"{np} without a place") : null,
                                                  nw > 0 ? L($"{nw} with a place worked out") : null }.Where(x => x != null));
            }, 15, tone: D.Secondary).Wrap().Visible(() => count() > 0),
            Switch(() => string.Join("|", rows().Take(6).Select(r => r.Path)) + "+" + Math.Max(0, count() - 6), _ =>
            {
                var r = rows();
                if (r.Count == 0) return null;
                var kids = r.Take(6).Select(x => (Control?)Thumb(x.Path, 34)).ToList();
                if (r.Count > 6) kids.Add(Text($"+{r.Count - 6}", 15, tone: D.Tertiary));
                return HStack(3, kids.ToArray()).Pad(0, 2, 0, 0).Left();
            }));

        // MARK: day

        var calendar = new CalendarDatePicker
        {
            SelectedDate = day, DisplayDateEnd = DateTime.Today, FontSize = 18, MaxWidth = 260,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsTodayHighlighted = true,
            SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "d MMM yyyy",
        };
        calendar.SelectedDateChanged += (_, _) =>
        {
            if (calendar.SelectedDate is { } d) day = d > DateTime.Today ? DateTime.Today : d.Date;
            else calendar.SelectedDate = day;      // a day is asked for: an emptied box goes back to the last one
        };
        var dateCard = Card(VStack(Align.Stretch, D.Space.S,
            Check(L("Day"), setDay),
            VStack(Align.Stretch, D.Space.S,
                calendar,
                Text(L("To the day. The time of day stays unknown; a merged copy writes it as noon."), 15, tone: D.Secondary).Wrap()
            ).Visible(() => setDay.Value)));

        // MARK: place

        var field = new TextBox { FontSize = 21, PlaceholderText = L("a city — or latitude, longitude") };
        field.FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace");
        field.Bind(f => { if ((f.Text ?? "") != placeText.Value) f.Text = placeText.Value; });
        field.TextChanged += (_, _) => { if ((field.Text ?? "") != placeText.Value) setText(field.Text ?? ""); };

        var under = Switch(() => placeText.Value.Length == 0 ? "" : parsed is { } p ? Fmt.F($"p{p.Lat}|{p.Lon}")
                               : suggestions.Count > 0 ? "s" + placeText.Value : "none", key =>
        {
            if (key.Length == 0)
                return Text(L("Type a city (\"Lisbon\", \"東京\"), or coordinates such as 39.9042, 116.4074 — a map app's copied coordinates work."), 15, tone: D.Secondary).Wrap();
            if (parsed is { } p)
                return HStack(Align.Start, 6,
                    Icon("checkmark.circle.fill", 15, D.Keep).Pad(0, 2, 0, 0),
                    Text(PlaceLabel(p.Lat, p.Lon) + "  ·  " + PrettyPlace(p.Lat, p.Lon), 15, tone: D.Keep).Wrap().Grow()).FillW();
            if (suggestions.Count > 0)
            {
                var list = suggestions.Select(s => (Control?)PlainBtn(
                    HStack(6,
                        Icon("mappin", 15, D.Secondary),
                        Text(s.FullLabel, 15).Truncate().Grow(),
                        s.Local.Count == 0 ? null : Text(s.Local[0], 15, tone: D.Tertiary)).FillW(),
                    () => { picked = s; setText(s.FullLabel); }).Pad(0, 2)).ToArray();
                return Box(VStack(Align.Stretch, 2, list), D.Track, radius: D.Radius.Small, pad: new Thickness(6));
            }
            return HStack(Align.Start, 6,
                Icon("exclamationmark.triangle.fill", 15, D.Attention).Pad(0, 2, 0, 0),
                Text(L("No such place or coordinate. Cities of 15,000+ people are listed; otherwise use latitude, longitude."), 15, tone: D.Attention).Wrap().Grow()).FillW();
        });

        var recent = Switch(() => string.Join("|", engine.RecentPlaces.Select(r => Fmt.F($"{r.Lat},{r.Lon},{r.Uses}"))), _ =>
        {
            if (engine.RecentPlaces.Count == 0) return null;
            var kids = new List<Control?> { Text(L("Recently used"), 15, FontWeight.Medium, D.Secondary) };
            foreach (var r in engine.RecentPlaces)
            {
                var b = LinkBtn(L($"{PlaceLabel(r.Lat, r.Lon)}  ·  {r.Uses} photo{(r.Uses == 1 ? "" : "s")}"), () => setText(coordinates(r.Lat, r.Lon)));
                if (b.Content is TextBlock t) t.TextTrimming = TextTrimming.CharacterEllipsis;
                kids.Add(b.Left());
            }
            return VStack(Align.Stretch, D.Space.S, kids.ToArray());
        });

        var placeCard = Card(VStack(Align.Stretch, D.Space.S,
            Check(L("Place"), setPlace),
            VStack(Align.Stretch, D.Space.S, field, under, recent).Visible(() => setPlace.Value)));

        // MARK: actions

        // The label wraps in a narrow panel, so the icon sits in the text rather than beside it.
        var applyLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var applyText = new Avalonia.Controls.Documents.Run();
        applyLabel.Inlines = new Avalonia.Controls.Documents.InlineCollection
        {
            new Avalonia.Controls.Documents.InlineUIContainer(Icon("square.and.pencil", 18, D.OnAccent).Pad(0, 0, 8, 0)) { BaselineAlignment = BaselineAlignment.Center },
            applyText,
        };
        applyLabel.Bind(_ => { var t = L($"Apply to {count()} photograph{(count() == 1 ? "" : "s")}"); if (applyText.Text != t) applyText.Text = t; });
        var apply = Btn("", () =>
            {
                engine.Fill(ids(), setDay.Value ? day : null, setPlace.Value ? parsed : null);
                clearSelection();
            }, prominent: true)
            .FillW().Disabled(() => !anything() || engine.Progress.Running);
        apply.Content = applyLabel;
        apply.HorizontalContentAlignment = HorizontalAlignment.Center;

        var accept = Btn(() =>
            {
                var one = rows().Count(r => r.WorkedOut) == 1;
                return L($"Accept the worked-out place{(one ? "" : "s")} as {(one ? "it is" : "they are")}");
            }, () => { engine.ConfirmPlaces(rows().Where(r => r.WorkedOut).ToList()); clearSelection(); }).Regular()
            .Visible(() => rows().Any(r => r.WorkedOut)).Disabled(() => engine.Progress.Running).Left();
        if (accept.Content is TextBlock label) label.TextWrapping = TextWrapping.Wrap;

        var clear = HStack(D.Space.S,
            Text(L("Clear what you entered:"), 15, tone: D.Secondary).Wrap().Grow(),
            Btn(L("Day"), () => engine.ClearFill(ids(), day: true, place: false)).Regular(),
            Btn(L("Place"), () => engine.ClearFill(ids(), day: false, place: true)).Regular()
        ).FillW().Visible(() => rows().Any(r => r.Entered)).Disabled(() => engine.Progress.Running);

        var editor = VStack(Align.Stretch, D.Space.L,
            dateCard,
            placeCard,
            apply,
            accept,
            clear,
            Text(L("A date or GPS a file records is never replaced; a place the app worked out is. Nothing on disk changes — a clean library writes these into its files."), 15, tone: D.Tertiary).Wrap()
        ).Visible(() => count() > 0);

        // dev aid, for a picture of the panel in use: a city typed, then chosen
        DevActions["fill-type"] = () => { DevAction("fill-select"); setText("Lisb"); };
        DevActions["fill-pick"] = () => { DevAction("fill-select"); setText("Lisb"); if (suggestions.Count > 0) { picked = suggestions[0]; setText(picked.FullLabel); } };

        return Scroll(VStack(Align.Stretch, D.Space.L,
            header,
            Text(L("Select photographs on the left — click, Ctrl-click or Shift-click. Then give them all a day, a place, or both."), 18, tone: D.Secondary).Wrap()
                .Visible(() => count() == 0),
            editor
        ).Pad(D.Space.L));
    }

    /// SwiftUI's `ViewThatFits` over "first · spacer · second" and "first over second":
    /// one row while both fit at their natural width, two rows (each left-aligned) when not.
    private sealed class OneRowOrTwo : Panel
    {
        private bool two;

        protected override Size MeasureOverride(Size available)
        {
            if (Children.Count < 2) return default;
            Control a = Children[0], b = Children[1];
            a.Measure(Size.Infinity); b.Measure(Size.Infinity);
            var one = a.DesiredSize.Width + D.Space.S + b.DesiredSize.Width;
            two = !double.IsInfinity(available.Width) && one > available.Width;
            var width = double.IsInfinity(available.Width) ? (two ? Math.Max(a.DesiredSize.Width, b.DesiredSize.Width) : one) : available.Width;
            return two ? new Size(width, a.DesiredSize.Height + D.Space.S + b.DesiredSize.Height)
                       : new Size(width, Math.Max(a.DesiredSize.Height, b.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            if (Children.Count < 2) return final;
            Control a = Children[0], b = Children[1];
            if (two)
            {
                a.Arrange(new Rect(0, 0, Math.Min(a.DesiredSize.Width, final.Width), a.DesiredSize.Height));
                b.Arrange(new Rect(0, a.DesiredSize.Height + D.Space.S, Math.Min(b.DesiredSize.Width, final.Width), b.DesiredSize.Height));
            }
            else
            {
                var h = Math.Max(a.DesiredSize.Height, b.DesiredSize.Height);
                a.Arrange(new Rect(0, (h - a.DesiredSize.Height) / 2, a.DesiredSize.Width, a.DesiredSize.Height));
                b.Arrange(new Rect(final.Width - b.DesiredSize.Width, (h - b.DesiredSize.Height) / 2, b.DesiredSize.Width, b.DesiredSize.Height));
            }
            return final;
        }
    }

    /// A checkbox whose label is a heading (`Toggle(isOn:)` with `.checkbox`).
    private static CheckBox Check(string label, State<bool> on)
    {
        var c = new CheckBox { Content = Text(label, 22, FontWeight.SemiBold), VerticalContentAlignment = VerticalAlignment.Center };
        c.Bind(x => { if (x.IsChecked != on.Value) x.IsChecked = on.Value; });
        c.IsCheckedChanged += (_, _) => { var v = c.IsChecked == true; if (v != on.Value) on.Value = v; };
        return c;
    }
}
