using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace PhotoMerge.App;

/// One place for the visual language, so spacing, type and colour stay consistent
/// as the app grows. Values are a scale, not arbitrary — every gap is a multiple
/// of 4. The look is quiet: a warm canvas, white cards that lift a little, one
/// accent, and orange only where the app worked something out or wants a look.
///
/// Colours are resource keys (see App.axaml), so they follow light and dark.
public static class D
{
    public static class Space { public const double Xs = 4, S = 8, M = 12, L = 16, Xl = 24, Xxl = 32; }
    public static class Radius { public const double Small = 8, Card = 14; }

    public const string Canvas = "PmCanvas", Surface = "PmSurface", Bar = "PmBar", Hairline = "PmHairline";
    public const string Primary = "PmPrimary", Secondary = "PmSecondary", Tertiary = "PmTertiary", Quaternary = "PmQuaternary";
    public const string Track = "PmTrack", Hover = "PmHover";
    public const string Accent = "PmAccent", AccentSoft = "PmAccentSoft";
    /// Orange means "inferred, or wants your attention". Never decoration.
    public const string Attention = "PmAttention", AttentionSoft = "PmAttentionSoft";
    public const string Keep = "PmKeep", KeepSoft = "PmKeepSoft";
    public const string Danger = "PmDanger", OnAccent = "PmOnAccent";

    /// The soft (tinted background) partner of a colour.
    public static string Soft(string key) => key switch
    {
        Attention => AttentionSoft, Keep => KeepSoft, Accent => AccentSoft, _ => Track,
    };

    public static DynamicResourceExtension Res(string key) => new(key);

    /// The brush as it is right now — for drawing code; controls should bind with `Res`.
    public static IBrush Brush(string key)
    {
        var app = Application.Current;
        if (app != null && app.TryGetResource(key, app.ActualThemeVariant, out var v) && v is IBrush b) return b;
        return Brushes.Gray;
    }
}

public enum Align { Start, Center, End, Stretch }

/// The builders views are written with. `using static PhotoMerge.App.V;`
public static class V
{
    // MARK: text

    public static TextBlock Text(string s, double size = 20, FontWeight weight = FontWeight.Normal, string tone = D.Primary)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center };
        t[!TextBlock.ForegroundProperty] = D.Res(tone);
        return t;
    }

    public static TextBlock Text(Func<string> s, double size = 20, FontWeight weight = FontWeight.Normal, string tone = D.Primary) =>
        Text("", size, weight, tone).Bind(t => { var v = s(); if (t.Text != v) t.Text = v; });

    // MARK: stacks

    private static Flex Stack(Orientation o, double spacing, Align align, Control?[] kids)
    {
        var f = new Flex { Orientation = o, Spacing = spacing };
        foreach (var k in kids) if (k != null) f.Children.Add(Cross(k, o, align));
        return f;
    }

    internal static Control Cross(Control k, Orientation o, Align align)
    {
        if (o == Orientation.Vertical)
        {
            if (!VX.GetFillW(k)) k.HorizontalAlignment = align switch
            {
                Align.Start => HorizontalAlignment.Left, Align.End => HorizontalAlignment.Right,
                Align.Stretch => HorizontalAlignment.Stretch, _ => HorizontalAlignment.Center,
            };
        }
        else if (!VX.GetFillH(k)) k.VerticalAlignment = align switch
        {
            Align.Start => VerticalAlignment.Top, Align.End => VerticalAlignment.Bottom,
            Align.Stretch => VerticalAlignment.Stretch, _ => VerticalAlignment.Center,
        };
        return k;
    }

    /// Children top to bottom, centred (SwiftUI's default). Null children are skipped.
    public static Flex VStack(double spacing, params Control?[] kids) => Stack(Orientation.Vertical, spacing, Align.Center, kids);
    /// `VStack(alignment: .leading, …)` is `VStack(Align.Start, …)`.
    public static Flex VStack(Align align, double spacing, params Control?[] kids) => Stack(Orientation.Vertical, spacing, align, kids);
    /// Children left to right, centred vertically. Use `Align.Start` for `.top`, `Align.End` for a text baseline.
    public static Flex HStack(double spacing, params Control?[] kids) => Stack(Orientation.Horizontal, spacing, Align.Center, kids);
    public static Flex HStack(Align align, double spacing, params Control?[] kids) => Stack(Orientation.Horizontal, spacing, align, kids);

    /// Takes up the room that is left in a stack.
    public static Control Spacer(double min = 0) => new Border { MinWidth = min, MinHeight = min }.Grow();

    /// Children on top of one another, centred.
    public static Panel ZStack(params Control?[] kids)
    {
        var p = new Panel();
        foreach (var k in kids) if (k != null)
        {
            if (!VX.GetFillW(k) && k.HorizontalAlignment == HorizontalAlignment.Stretch) k.HorizontalAlignment = HorizontalAlignment.Center;
            if (!VX.GetFillH(k) && k.VerticalAlignment == VerticalAlignment.Stretch) k.VerticalAlignment = VerticalAlignment.Center;
            p.Children.Add(k);
        }
        return p;
    }

    public static Control Divider() => new Border { Height = 1, [!Border.BackgroundProperty] = D.Res(D.Hairline) }.FillW();
    public static Control VDivider(double height = double.NaN) =>
        new Border { Width = 1, Height = height, [!Border.BackgroundProperty] = D.Res(D.Hairline) };

    public static ScrollViewer Scroll(Control child) => new ScrollViewer
    {
        Content = child, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    }.FillW().FillH();

    /// A box: background, border, corner radius, padding — all optional.
    public static Border Box(Control? child, string? bg = null, string? border = null, double radius = 0, Thickness? pad = null, double borderWidth = 1)
    {
        var b = new Border { Child = child, CornerRadius = new CornerRadius(radius), Padding = pad ?? default };
        if (bg != null) b[!Border.BackgroundProperty] = D.Res(bg);
        if (border != null) { b[!Border.BorderBrushProperty] = D.Res(border); b.BorderThickness = new Thickness(borderWidth); }
        return b;
    }

    // MARK: what changes

    /// Shows `build(key)`, rebuilt only when `key()` changes. SwiftUI's `switch` in a
    /// body, and `.id(x)`: a new key is a fresh view with fresh state.
    public static Control Switch<K>(Func<K> key, Func<K, Control?> build)
    {
        var host = new Decorator();
        var has = false; K? last = default;
        return host.Bind(h =>
        {
            var k = key();
            if (has && EqualityComparer<K>.Default.Equals(k, last)) return;
            has = true; last = k;
            h.Child = build(k);
        });
    }

    /// Shows `then()` while `cond()` holds (and `otherwise()` while it does not).
    public static Control If(Func<bool> cond, Func<Control?> then, Func<Control?>? otherwise = null)
    {
        var host = new Decorator();
        bool? last = null;
        return host.Bind(h =>
        {
            var c = cond();
            if (last == c) return;
            last = c;
            h.Child = c ? then() : otherwise?.Invoke();
            h.IsVisible = h.Child != null;
        });
    }

    /// One child per item, kept in step with `items()`. A child is rebuilt when its
    /// item changes (items are compared with `Equals`) and reused when it does not.
    public static Panel ForEach<T>(Func<IEnumerable<T>> items, Func<T, object> key, Func<T, Control> build, Panel? panel = null) where T : notnull
    {
        var host = panel ?? new Flex { Orientation = Orientation.Vertical, Spacing = D.Space.M };
        var shown = new List<(object Key, T Item, Control View)>();
        return host.Bind(h =>
        {
            var now = items().ToList();
            if (now.Count == shown.Count)
            {
                var same = true;
                for (var i = 0; i < now.Count && same; i++)
                    same = Equals(key(now[i]), shown[i].Key) && EqualityComparer<T>.Default.Equals(now[i], shown[i].Item);
                if (same) return;
            }
            var old = new Dictionary<object, (T Item, Control View)>();
            foreach (var s in shown) old[s.Key] = (s.Item, s.View);
            var next = new List<(object, T, Control)>();
            foreach (var it in now)
            {
                var k = key(it);
                if (old.TryGetValue(k, out var o) && EqualityComparer<T>.Default.Equals(o.Item, it)) { next.Add((k, it, o.View)); old.Remove(k); }
                else
                {
                    var v = build(it);
                    if (h is Flex f) Cross(v, f.Orientation, Align.Stretch);
                    next.Add((k, it, v));
                }
            }
            // unchanged order and membership at the front is the common case; otherwise relay the lot
            h.Children.Clear();
            foreach (var n in next) h.Children.Add(n.Item3);
            shown.Clear(); shown.AddRange(next);
        });
    }

    // MARK: buttons

    private static Button MakeButton(object content, Action action, string classes)
    {
        var b = new Button { Content = content };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Classes.Add(c);
        b.Click += (_, e) => { e.Handled = true; action(); Ui.Invalidate(); };
        return b;
    }

    private static Control Label(Control text, string? icon, double iconSize, string iconTone)
    {
        if (icon == null) return text;
        // the text takes what the icon leaves, so a label squeezed by its row can end in "…"
        var row = new DockPanel { LastChildFill = true };
        var i = Icons.Make(icon, iconSize, iconTone);
        i.Margin = new Thickness(0, 0, 8, 0); i.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(i, Dock.Left);
        text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(i);
        row.Children.Add(text);
        return row;
    }

    /// The app's button. `prominent` is the one thing to press on a screen. A label
    /// squeezed by its row ends in "…" rather than being cut off.
    public static Button Btn(string label, Action action, bool prominent = false, string? icon = null, bool destructive = false) =>
        MakeButton(Label(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis }, icon, 18, prominent ? D.OnAccent : destructive ? D.Danger : D.Primary), action,
                   "big" + (prominent ? " prominent" : "") + (destructive ? " destructive" : ""));

    public static Button Btn(Func<string> label, Action action, bool prominent = false, string? icon = null) =>
        MakeButton(Label(new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis }.Bind(t => t.Text = label()), icon, 18, prominent ? D.OnAccent : D.Primary), action,
                   "big" + (prominent ? " prominent" : ""));

    /// A button that looks like a link.
    public static Button LinkBtn(string label, Action action, double size = 15) =>
        MakeButton(new TextBlock { Text = label, FontSize = size }, action, "plain link");
    public static Button LinkBtn(Func<string> label, Action action, double size = 15) =>
        MakeButton(new TextBlock { FontSize = size }.Bind(t => t.Text = label()), action, "plain link");

    /// Anything, made pressable, with no chrome of its own (`.buttonStyle(.plain)`).
    public static Button PlainBtn(Control content, Action action) => MakeButton(content, action, "plain");

    // MARK: pieces

    public static Control Icon(string name, double size = 20, string tone = D.Secondary, double weight = 2) => Icons.Make(name, size, tone, weight);

    /// An icon and a text side by side (`Label(_:systemImage:)`).
    public static Control IconLabel(string text, string icon, double size = 18, string tone = D.Secondary, FontWeight weight = FontWeight.Normal) =>
        HStack(8, Icon(icon, size, tone), Text(text, size, weight, tone));

    /// A white card that lifts a little off the canvas.
    public static Border Card(Control content, double pad = D.Space.L)
    {
        var b = Box(content, D.Surface, D.Hairline, D.Radius.Card, new Thickness(pad));
        b.BoxShadow = new BoxShadows(new BoxShadow { Blur = 8, OffsetY = 2, Color = Color.FromArgb(13, 0, 0, 0) });
        return b.FillW();
    }

    public static Control SectionLabel(string text)
    {
        var bar = new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), [!Border.BackgroundProperty] = D.Res(D.Accent) };
        var t = Text(text.ToUpperInvariant(), 15, FontWeight.SemiBold, D.Secondary);
        t.LetterSpacing = 1.0;
        return HStack(D.Space.S, bar, t);
    }

    /// A small pill stating where a fact came from. Grey when it was read off the file,
    /// orange when the app worked it out — the distinction the whole product rests on.
    public static Control SourcePill(string text, bool inferred)
    {
        // the catalog's own words ("exif · tag"), shown in the language chosen
        var t = Text(string.Join(" · ", text.Split(" · ").Select(Ldyn)), 16, FontWeight.Medium, inferred ? D.Attention : D.Secondary);
        return Box(t, inferred ? D.AttentionSoft : D.Track, radius: 99, pad: new Thickness(8, 2));
    }

    public static Control Badge(string text, string color = D.Secondary) => BadgeBox(Text(text, 14, FontWeight.Bold, color), color);
    public static Control Badge(Func<string> text, string color = D.Secondary) => BadgeBox(Text(text, 14, FontWeight.Bold, color), color);

    private static Control BadgeBox(TextBlock t, string color)
    {
        t.LetterSpacing = 0.4;
        // one line, never squeezed: "DUPLICATE" stacked letter by letter in a narrow pane
        t.TextWrapping = TextWrapping.NoWrap; t.MaxLines = 1;
        var b = Box(t, D.Soft(color), radius: 99, pad: new Thickness(8, 3));
        b.MinWidth = 0;
        return new FixedSize { Child = b };
    }

    /// A headline number. The label is what it means; the meter, when present, shows
    /// how much of the whole it covers — a percentage you can read without arithmetic.
    /// `compact`: smaller, for a window too narrow for the full row.
    public static Control Metric(Func<string> value, Func<string> label, Func<string?>? tint = null, Func<double?>? fraction = null, Func<string?>? help = null, bool compact = false)
    {
        var v = new TextBlock { FontSize = compact ? 25 : 32, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.NoWrap }.Bind(t =>
        {
            t.Text = value();
            t[!TextBlock.ForegroundProperty] = D.Res(tint?.Invoke() ?? D.Primary);
        });
        var l = Text(() => label().ToUpperInvariant(), compact ? 12 : 14, FontWeight.SemiBold, D.Tertiary);
        l.LetterSpacing = compact ? 0.3 : 0.8;
        l.TextWrapping = TextWrapping.NoWrap;
        var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        var meter = new Panel { Width = 52, Height = 4, Margin = new Thickness(0, 2, 0, 0) };
        meter.Children.Add(new Border { CornerRadius = new CornerRadius(2), [!Border.BackgroundProperty] = D.Res(D.Quaternary) });
        meter.Children.Add(fill);
        meter.Bind(m =>
        {
            var f = fraction?.Invoke();
            m.IsVisible = f != null;
            fill.Width = 52 * Math.Clamp(f ?? 0, 0, 1);
            fill[!Border.BackgroundProperty] = D.Res(tint?.Invoke() ?? D.Accent);
        });
        var stack = VStack(Align.Start, 3, v, l, meter);
        if (help != null) stack.Bind(s => ToolTip.SetTip(s, help()));
        return stack;
    }

    /// A percentage as a ring, the number inside it.
    public static Control Ring(Func<double> fraction, double size = 76, string? tint = null)
    {
        var ring = new RingControl { Width = size, Height = size, Tint = tint ?? D.Accent };
        var label = new TextBlock { FontSize = size * 0.29, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        label[!TextBlock.ForegroundProperty] = D.Res(D.Primary);
        var p = new Panel { Width = size, Height = size };
        p.Children.Add(ring); p.Children.Add(label);
        return p.Bind(_ =>
        {
            var f = fraction();
            if (double.IsNaN(f)) f = 0;
            ring.Fraction = Math.Clamp(f, 0, 1);
            // rounded down, as every other percentage in the app: 34 of 37 is 91 % here
            // and on the Save page alike, and 100 % means every one
            label.Text = $"{(int)Math.Floor(f * 100 + 1e-9)}%";
        });
    }

    public static Control EmptyState(string icon, string title, string message, Control? actions = null)
    {
        var disc = new Panel { Width = 104, Height = 104 };
        disc.Children.Add(new Ellipse { [!Shape.FillProperty] = D.Res(D.Track) });
        disc.Children.Add(Icons.Make(icon, 42, D.Secondary, 1.5).Center());
        var msg = Text(message, 18, tone: D.Secondary).Wrap().MaxW(420);
        msg.TextAlignment = TextAlignment.Center;
        var col = VStack(D.Space.L, disc, VStack(D.Space.Xs, Text(title, 26, FontWeight.SemiBold), msg), actions);
        col.HorizontalAlignment = HorizontalAlignment.Center; col.VerticalAlignment = VerticalAlignment.Center;
        return new Panel { Children = { col } }.FillW().FillH();
    }

    /// A segmented choice, drawn to match the type: a grey track, and the chosen
    /// segment a white pill that floats a little.
    public static Control Segments<T>(Func<T> get, Action<T> set, params (T Value, Func<string> Label)[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var it in items)
        {
            var text = new TextBlock { FontSize = 18 };
            var pill = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(16, 7), Child = text };
            var b = PlainBtn(pill, () => set(it.Value));
            b.Bind(_ =>
            {
                var on = EqualityComparer<T>.Default.Equals(get(), it.Value);
                text.Text = it.Label();
                text.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
                text[!TextBlock.ForegroundProperty] = D.Res(on ? D.Primary : D.Secondary);
                if (on)
                {
                    pill[!Border.BackgroundProperty] = D.Res(D.Surface);
                    pill.BoxShadow = new BoxShadows(new BoxShadow { Blur = 3, OffsetY = 1, Color = Color.FromArgb(26, 0, 0, 0) });
                }
                else { pill.Background = Brushes.Transparent; pill.BoxShadow = default; }
            });
            row.Children.Add(b);
        }
        var track = Box(row, D.Track, radius: 12, pad: new Thickness(3));
        return track.Left();
    }
    public static Control Segments<T>(Func<T> get, Action<T> set, params (T Value, string Label)[] items) =>
        Segments(get, set, items.Select(i => (i.Value, (Func<string>)(() => i.Label))).ToArray());

    /// The first of `options` that fits the width offered, at its natural width
    /// (SwiftUI's `ViewThatFits(in: .horizontal)`); the last one when none does,
    /// given the width there is. All are built; only the one chosen is shown.
    public static Control ViewThatFits(params Control[] options)
    {
        var p = new FitsPanel();
        foreach (var o in options) p.Children.Add(o);
        return p;
    }

    /// A progress bar that follows `fraction()` (0…1).
    public static Control Meter(Func<double> fraction, double width = 160)
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Width = width, Height = 6, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        return bar.Bind(b => b.Value = Math.Clamp(fraction(), 0, 1));
    }

    /// The spinning "busy" mark.
    public static Control Spinner(double size = 18) =>
        new ProgressBar { IsIndeterminate = true, Width = size * 2, Height = 4, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };

    /// A picture of the file at `path`, `side` points square, loaded in the background.
    public static Control Thumb(string path, double side, double radius = 6) => new ThumbControl(path, side, radius);
}

/// The modifiers: `.Grow()`, `.Pad(…)`, `.Tip(…)`, `.Enabled(() => …)`…
public static class VX
{
    private static readonly AttachedProperty<bool> FillWProperty = AvaloniaProperty.RegisterAttached<Control, Control, bool>("FillW");
    private static readonly AttachedProperty<bool> FillHProperty = AvaloniaProperty.RegisterAttached<Control, Control, bool>("FillH");
    internal static bool GetFillW(Control c) => c.GetValue(FillWProperty);
    internal static bool GetFillH(Control c) => c.GetValue(FillHProperty);

    /// Share the room left over in the enclosing stack (a wrapping text in an HStack needs this).
    public static T Grow<T>(this T c, double share = 1) where T : Control { Flex.SetGrow(c, share); return c; }

    /// `.frame(maxWidth: .infinity)`: as wide as the container, whatever the stack's alignment.
    public static T FillW<T>(this T c) where T : Control { c.SetValue(FillWProperty, true); c.HorizontalAlignment = HorizontalAlignment.Stretch; return c; }
    public static T FillH<T>(this T c) where T : Control { c.SetValue(FillHProperty, true); c.VerticalAlignment = VerticalAlignment.Stretch; return c; }

    /// Fix the alignment inside the container, whatever the stack's own alignment says.
    public static T Left<T>(this T c) where T : Control { c.SetValue(FillWProperty, true); c.HorizontalAlignment = HorizontalAlignment.Left; return c; }
    public static T Right<T>(this T c) where T : Control { c.SetValue(FillWProperty, true); c.HorizontalAlignment = HorizontalAlignment.Right; return c; }
    public static T Top<T>(this T c) where T : Control { c.SetValue(FillHProperty, true); c.VerticalAlignment = VerticalAlignment.Top; return c; }
    public static T Bottom<T>(this T c) where T : Control { c.SetValue(FillHProperty, true); c.VerticalAlignment = VerticalAlignment.Bottom; return c; }
    public static T Center<T>(this T c) where T : Control
    {
        c.SetValue(FillWProperty, true); c.SetValue(FillHProperty, true);
        c.HorizontalAlignment = HorizontalAlignment.Center; c.VerticalAlignment = VerticalAlignment.Center; return c;
    }
    public static T CenterH<T>(this T c) where T : Control { c.SetValue(FillWProperty, true); c.HorizontalAlignment = HorizontalAlignment.Center; return c; }

    /// Space around the control (SwiftUI's `.padding`).
    public static T Pad<T>(this T c, double all) where T : Control { c.Margin = new Thickness(all); return c; }
    public static T Pad<T>(this T c, double horizontal, double vertical) where T : Control { c.Margin = new Thickness(horizontal, vertical); return c; }
    public static T Pad<T>(this T c, double left, double top, double right, double bottom) where T : Control { c.Margin = new Thickness(left, top, right, bottom); return c; }

    public static T W<T>(this T c, double w) where T : Control { c.Width = w; return c; }
    public static T H<T>(this T c, double h) where T : Control { c.Height = h; return c; }
    public static T MinW<T>(this T c, double w) where T : Control { c.MinWidth = w; return c; }
    public static T MaxW<T>(this T c, double w) where T : Control { c.MaxWidth = w; return c; }
    public static T MinH<T>(this T c, double h) where T : Control { c.MinHeight = h; return c; }
    public static T MaxH<T>(this T c, double h) where T : Control { c.MaxHeight = h; return c; }

    public static T Tip<T>(this T c, string? tip) where T : Control
    {
        if (!string.IsNullOrEmpty(tip)) { ToolTip.SetTip(c, tip); ToolTip.SetShowOnDisabled(c, true); }
        return c;
    }
    public static T Tip<T>(this T c, Func<string?> tip) where T : Control
    {
        ToolTip.SetShowOnDisabled(c, true);
        return c.Bind(x => { var t = tip(); ToolTip.SetTip(x, string.IsNullOrEmpty(t) ? null : t); });
    }

    public static T Enabled<T>(this T c, Func<bool> on) where T : Control => c.Bind(x => x.IsEnabled = on());
    public static T Disabled<T>(this T c, Func<bool> off) where T : Control => c.Bind(x => x.IsEnabled = !off());
    public static T Visible<T>(this T c, Func<bool> on) where T : Control => c.Bind(x => x.IsVisible = on());
    public static T Dim<T>(this T c, double opacity) where T : Control { c.Opacity = opacity; return c; }

    public static T OnTap<T>(this T c, Action action) where T : Control
    {
        c.Cursor = new Cursor(StandardCursorType.Hand);
        if (c is Border b && b.Background == null) b.Background = Brushes.Transparent;   // hit-testable
        c.Tapped += (_, e) => { e.Handled = true; action(); Ui.Invalidate(); };
        return c;
    }
    public static T OnDoubleTap<T>(this T c, Action action) where T : Control
    {
        c.DoubleTapped += (_, e) => { e.Handled = true; action(); Ui.Invalidate(); };
        return c;
    }

    // text
    public static TextBlock Wrap(this TextBlock t) { t.TextWrapping = TextWrapping.Wrap; return t; }
    public static TextBlock Lines(this TextBlock t, int max) { t.MaxLines = max; t.TextTrimming = TextTrimming.CharacterEllipsis; if (max > 1) t.TextWrapping = TextWrapping.Wrap; return t; }
    public static TextBlock Truncate(this TextBlock t, bool middle = false)
    {
        t.MaxLines = 1; t.TextTrimming = middle ? TextTrimming.PathSegmentEllipsis : TextTrimming.CharacterEllipsis; return t;
    }
    public static TextBlock Mono(this TextBlock t) { t.FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"); return t; }
    public static TextBlock Centered(this TextBlock t) { t.TextAlignment = TextAlignment.Center; return t; }
    public static TextBlock Tone(this TextBlock t, Func<string> tone) => t.Bind(x => x[!TextBlock.ForegroundProperty] = D.Res(tone()));
    public static TextBlock Selectable(this TextBlock t) => t;

    public static Border Bg(this Border b, string key) { b[!Border.BackgroundProperty] = D.Res(key); return b; }

    /// Wrap in a box with a background (and optional padding) — for a bar or a tinted strip.
    public static Border On(this Control c, string bg, Thickness? pad = null) => V.Box(c, bg, pad: pad);
}

/// A child measured at its natural size whatever its parent offers (`.fixedSize()`):
/// it overflows rather than squeezes or wraps.
public sealed class FixedSize : Decorator
{
    protected override Size MeasureOverride(Size available)
    {
        Child?.Measure(Size.Infinity);
        return Child?.DesiredSize ?? default;
    }
    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(0, 0, Math.Max(final.Width, Child.DesiredSize.Width), Math.Max(final.Height, Child.DesiredSize.Height)));
        return final;
    }
}

/// `V.ViewThatFits`: shows the first child that fits the width at its natural size,
/// else the last at the width there is. The others are laid out out of sight.
public sealed class FitsPanel : Panel
{
    private int chosen;

    public FitsPanel() { ClipToBounds = true; }

    protected override Size MeasureOverride(Size available)
    {
        var kids = Children.ToList();
        if (kids.Count == 0) return default;
        chosen = kids.Count - 1;
        for (var i = 0; i < kids.Count - 1; i++)
        {
            kids[i].Measure(new Size(double.PositiveInfinity, available.Height));
            if (kids[i].DesiredSize.Width <= available.Width + 0.5) { chosen = i; break; }
        }
        var c = kids[chosen];
        c.Measure(available);
        var d = c.DesiredSize;
        return new Size(double.IsInfinity(available.Width) ? d.Width : Math.Min(d.Width, available.Width), d.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(i == chosen ? new Rect(final) : new Rect(0, -100000, final.Width, final.Height));
        return final;
    }
}

/// The arc of `V.Ring`.
public sealed class RingControl : Control
{
    public static readonly StyledProperty<double> FractionProperty = AvaloniaProperty.Register<RingControl, double>(nameof(Fraction));
    public double Fraction { get => GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public string Tint { get; set; } = D.Accent;

    static RingControl() { AffectsRender<RingControl>(FractionProperty); }

    public RingControl() { ActualThemeVariantChanged += (_, _) => InvalidateVisual(); }

    public override void Render(DrawingContext ctx)
    {
        const double line = 7;
        var r = Math.Min(Bounds.Width, Bounds.Height) / 2 - line / 2;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        ctx.DrawEllipse(null, new Pen(D.Brush(D.Track), line), c, r, r);
        var f = Math.Clamp(Fraction, 0, 1);
        if (f <= 0) return;
        var pen = new Pen(D.Brush(Tint), line, lineCap: PenLineCap.Round);
        if (f >= 0.9999) { ctx.DrawEllipse(null, pen, c, r, r); return; }
        var a = f * 2 * Math.PI;
        var start = new Point(c.X, c.Y - r);
        var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(start, false);
            s.ArcTo(end, new Size(r, r), 0, f > 0.5, SweepDirection.Clockwise);
            s.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }
}
