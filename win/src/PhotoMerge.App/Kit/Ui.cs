using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PhotoMerge.App;

/// How the window stays in step with the engine.
///
/// A view is built once, as ordinary controls. Anything in it that depends on
/// state — a text, whether a button is enabled, which pane is showing — is given
/// as a function (`Text(() => …)`, `.Enabled(() => …)`, `Switch(() => key, …)`).
/// Whenever state changes, `Ui.Invalidate()` is called (the engine does it for
/// every property it publishes) and every such function in the window is run
/// again, once, at the next idle moment. A function that returns what it returned
/// before changes nothing, so this is cheap, and nothing ever has to say what it
/// depends on.
public static class Ui
{
    private static readonly List<Control> live = new();          // attached controls with updaters, parents first
    private static readonly AttachedProperty<List<Action>?> UpdatersProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, List<Action>?>("Updaters");
    private static bool pending;

    /// Something changed: re-run every bound function, soon. Safe from any thread.
    public static void Invalidate()
    {
        if (pending) return;
        pending = true;
        Dispatcher.UIThread.Post(() => { pending = false; Refresh(); }, DispatcherPriority.Background);
    }

    /// Run `action` on the UI thread and then refresh.
    public static void Post(Action action) => Dispatcher.UIThread.Post(() => { action(); Invalidate(); });

    public static void Refresh()
    {
        foreach (var c in live.ToArray())
        {
            if (TopLevel.GetTopLevel(c) == null) continue;   // removed by an earlier update in this pass
            Run(c);
        }
    }

    private static void Run(Control c)
    {
        var list = c.GetValue(UpdatersProperty);
        if (list == null) return;
        foreach (var u in list.ToArray())
        {
            try { u(); }
            catch (Exception e) { PhotoMerge.Format.DebugLog(() => "ui update failed: " + e); }
        }
    }

    /// Keep `update` running against `control` for as long as it is in the window.
    public static T Bind<T>(this T control, Action<T> update) where T : Control
    {
        var list = control.GetValue(UpdatersProperty);
        if (list == null)
        {
            list = new List<Action>();
            control.SetValue(UpdatersProperty, list);
            control.AttachedToVisualTree += (_, _) => { if (!live.Contains(control)) live.Add(control); Run(control); };
            control.DetachedFromVisualTree += (_, _) => live.Remove(control);
        }
        list.Add(() => update(control));
        update(control);
        return control;
    }
}

/// A value a view keeps for itself — SwiftUI's `@State`. Setting it refreshes the window.
public sealed class State<T>
{
    private T value;
    public State(T initial) { value = initial; }
    public T Value
    {
        get => value;
        set { if (EqualityComparer<T>.Default.Equals(this.value, value)) return; this.value = value; Ui.Invalidate(); }
    }
    public static implicit operator T(State<T> s) => s.value;
}
