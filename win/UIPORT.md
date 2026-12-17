# Porting the SwiftUI views to Avalonia

The macOS views are in `../app/Sources/*View*.swift`, `Views.swift`, `TimelineChart.swift`.
The Windows views are C# code (no XAML) in `src/PhotoMerge.App/Views/`, built with the
small toolkit in `src/PhotoMerge.App/Kit/`. **Read `Kit/Ui.cs`, `Kit/V.cs`, `Kit/Flex.cs`,
`Kit/Thumbs.cs`, `Kit/Dialogs.cs` and the two finished examples `Views/Shell.cs` and
`Views/GuidedView.cs` (compare the latter with `GuidedView.swift` and `App.swift`) before
writing anything** — they show every pattern you need.

Port faithfully: same layout, same sizes and spacings, same texts, same behaviour,
same doc comments. This is a translation, not a redesign.

## Shape of a view

- Every SwiftUI `struct X: View` becomes a method `public static Control X(…)` in
  `public static partial class Views` (namespace `PhotoMerge.App`), with the struct's
  `let`/`var` inputs as parameters. `using static PhotoMerge.App.V;` at the top.
- The engine is `engine` (a static in `Views`). It is `PhotoMerge.Engine`, in
  `src/PhotoMerge.Core/Engine.cs` — **read it**: it is the port of `Engine.swift`, members
  PascalCased (`engine.Stats`, `engine.Progress.Running`, `engine.SourceInfos` (Swift
  `sourceInfo`), `engine.SettledDays` (Swift `settled`), `engine.TidyNow()` (Swift `tidy()`),
  `engine.PathOfFile(id)` / `engine.PathOfCluster(id)` (Swift `path(file:)`/`path(cluster:)`),
  `engine.SetFillFilter(f)` instead of assigning `fillFilter` then `loadFill()`).
  Methods that opened a system dialog in Swift take the answer instead:
  `engine.SetDestination(path)` (Swift `chooseDestination()`), `engine.ExportFindings(path)`;
  the view shows the dialog with `Dialogs.PickFolders` / `Dialogs.SaveFile` (both async).
- The ported engine types are in `src/PhotoMerge.Core/*.cs`; names follow `PORTING.md`
  (members PascalCase; a member that clashes with a nested type has a `Value` suffix:
  `card.KindValue`, `pair.OutcomeValue`, `finding.KindValue`, `Tidy.PlanValue`,
  `Act.SummaryValue`; raw strings via `.RawValue()`; `Filter.allCases` →
  `Decisions.FilterAllCases` / `Manual.FilterAllCases`; `filter.Sql()`, `filter.Id()`).
  Check the actual C# file for any member you use. Do not edit Core or Kit files; if you
  truly need something added there, say so in your report and work around it locally.
- The free functions `ByteString`, `Pretty`, `PrettyPlace`, `PlaceLabel`, `IsInferred` are
  in scope everywhere. `n.formatted()` → `Num(n)`.

## State and reactivity (the one thing that differs from SwiftUI)

A view function runs **once** and returns controls. Nothing re-runs it. So:

- Anything that reads engine state or local state must be given as a **function**:
  `Text(() => …)`, `.Visible(() => …)`, `.Enabled(() => …)` / `.Disabled(() => …)`,
  `.Tip(() => …)`, `Btn(() => label, action)`, `Badge(() => …)`, `Metric`, `Ring`,
  or the general `.Bind(c => { … set properties of c … })`. Every such function is
  re-run after every change (cheaply), so never do slow work in one — no SQL, no file
  access. (`engine.Asset(id)` runs queries: call it inside a `Switch` keyed on the id,
  not in a binding.)
- Structure that changes uses `If(() => cond, () => view)`, `Switch(() => key, key => view)`
  (rebuilds only when the key changes; SwiftUI `.id(x)` and `switch` both map to it) and
  `ForEach(() => items, item => key, item => view, panel?)`. `ForEach` rebuilds a child when
  its item is no longer `Equals` to what it was built from; for class items give a key
  that changes with the content (see `group.Signature` in GuidedView).
  A view built inside `Switch`/`If`/`ForEach` may read state directly while building,
  because it is rebuilt when its key changes — but only that key.
- `@State` → `var x = new State<T>(initial);` read `x.Value` inside bound functions; set
  `x.Value = …` (refreshes automatically). Button actions refresh automatically too.
  After changing a plain engine field directly (e.g. `engine.DecisionSelection = id`),
  nothing else is needed inside a button/tap action; elsewhere call `Ui.Invalidate()`.
- `.onAppear { … }` → just do it while building (or in `control.AttachedToVisualTree`).
- `.task`/async work → `Task.Run(…)` then `Ui.Post(() => …)` to come back.
- `@FocusState`, animations, transitions, hover effects: drop them.

## Layout

- `VStack(alignment: .leading, spacing: 8) { … }` → `VStack(Align.Start, 8, a, b, c)`;
  default alignment is centre: `VStack(8, …)`. `HStack(alignment: .top, …)` →
  `HStack(Align.Start, …)`; `.firstTextBaseline` → `Align.End` or default. `null` children are skipped.
- `Spacer()` → `Spacer()`. **A wrapping text (or a column containing one) inside an HStack
  must be `.Grow()`**, otherwise it is measured unbounded and never wraps; then drop the
  trailing `Spacer()`. An HStack/VStack that should span the available width needs
  `.FillW()` (a stack inside a start-aligned VStack is only as wide as its content).
- `.frame(maxWidth: .infinity)` → `.FillW()`; `.frame(maxWidth: .infinity, alignment: .leading)`
  on a child → `.Left()` or make the parent `Align.Stretch`. `.frame(width:)` → `.W()`, etc.
- `.padding(x)` → `.Pad(x)` (it sets Margin). A background that should include the padding
  needs a box: `V.Box(child, bg: D.Surface, border: D.Hairline, radius: 8, pad: new Thickness(12))`
  or `child.On(D.Bar, new Thickness(…))`.
- `ScrollView` → `Scroll(child)`; a page is `Page(maxWidth, content)`; a fixed header/footer
  around a filling middle is `Docked(top[], middle, bottom…)` (see GuidedView).
- `ZStack` → `ZStack(…)`; `Divider()` → `Divider()`; vertical → `VDivider()`.
- `LazyVGrid(adaptive)` → `new WrapGrid { MinCell, MaxCell, Gap, RowGap }` and add children.
  **Long lists (hundreds of rows) must be virtualised**: use an Avalonia `ListBox` with
  `ItemsSource` and `ItemTemplate = new FuncDataTemplate<T>((item, _) => RowView(item), supportsRecycling: false)`,
  set `ItemsSource` in a `.Bind` only when the list reference changed, and style it plain
  (transparent background, no padding). For a grid of thousands of thumbnails, feed the
  ListBox rows of N items each (chunk by the columns that fit the current width).
  `NavigationSplitView`/`HSplitView` → a `Grid` with columns or a `DockPanel`.
- `List(selection:)` → `ListBox` with `SelectionMode`, or tappable rows with a bound background.

## Pieces

- Text: `Text("…", size, FontWeight.SemiBold, D.Secondary)`; `.Wrap()`, `.Lines(n)`,
  `.Truncate(middle: true)` for paths, `.Mono()`, `.Centered()`. Default size is 20, as in the Mac app
  (the Swift views set explicit sizes almost everywhere — keep the numbers).
  `.foregroundStyle(.secondary/.tertiary/.quaternary)` → tone `D.Secondary/D.Tertiary/D.Quaternary`;
  `D.attention` → `D.Attention`, `D.keep` → `D.Keep`, `Color.accentColor` → `D.Accent`,
  red/destructive → `D.Danger`. Colours are resource keys (strings); bind a brush with
  `control[!Border.BackgroundProperty] = D.Res(key)`; tinted backgrounds use `D.Soft(key)`.
- Buttons: `Btn("Label", action)`, `prominent: true` for `.bigProminent`, `icon: "sf.name"`,
  `destructive: true`; `LinkBtn` for `.link`/`.borderless`; `PlainBtn(content, action)` for
  `.plain`. `.onTapGesture` → `.OnTap(action)`. `.help("…")` → `.Tip("…")`.
- Icons keep their SF Symbols names: `Icon("mappin.and.ellipse", size, tone)`. The known
  names are the keys in `Kit/Icons.cs`; if you need one that is missing, use the nearest
  existing one and list it in your report.
- `Card { … }` → `Card(content)`; `SectionLabel`, `SourcePill(text, inferred)`, `Badge`,
  `Ring`, `Metric`, `EmptyState(icon, title, message, actions)`, `Segments(get, set, items…)`.
- `Thumb(path: p, side: 84)` → `Thumb(p, 84)`. A large preview that shows the whole picture:
  `new ThumbControl(path, width, radius, fit: true, height: h)`.
- Pickers: `Picker`/menus → Avalonia `ComboBox` (FontSize 18) or `Segments`; `Toggle` →
  `CheckBox` or `ToggleSwitch`; `Slider` → `Slider`; `TextField` → `TextBox` (set `Watermark`
  for the prompt; in Avalonia 12 it may be `PlaceholderText` — use whichever compiles);
  `DatePicker` → `CalendarDatePicker`; `Stepper` → `NumericUpDown`. For two-way controls: set
  the control from state in a `.Bind`, and write state back in the control's change event
  (guard against feedback: only write when the value differs).
- `.sheet` → `Dialogs.Sheet(title, close => content)`; `.alert`/`confirmationDialog` →
  `await Dialogs.Confirm(title, message, ok, cancel, destructive)`; `.popover` → Avalonia `Flyout`
  on a button (`button.Flyout = new Flyout { Content = … }`).
- `NSWorkspace.shared.activateFileViewerSelecting` → `Platform.Reveal(path)`;
  `NSWorkspace.shared.open(url)` → `Platform.Open(path)`. QuickLook → `Platform.Open(path)`.
- Charts (Swift Charts) → draw them: a custom `Control` overriding `Render(DrawingContext)`
  (see `RingControl` in `Kit/V.cs` for the pattern; brushes via `D.Brush(key)`, call
  `InvalidateVisual()` when data changes via `.Bind`).

## Wording for Windows

Keep every string, with these substitutions: "⌘Z" → "Ctrl+Z", "⌘R" → "Ctrl+R", "⇧⌘Z" → "Ctrl+Y",
"⌥⌘A" → "Ctrl+Alt+A", "⌘1…⌘7" → "Ctrl+1…Ctrl+7"; "the Trash" → "the Recycle Bin"; "Finder" →
"File Explorer"; "Show in Finder" → "Show in File Explorer"; "macOS" → "Windows"; "your Mac" →
"your PC"; "System Settings → Privacy & Security…" guidance → the Windows equivalent
(folder Properties → Security). The Apple Photos library button/mentions are dropped
(there is no Photos library on Windows); "a Photos library" in general prose may stay
where it is about a Mac drive.

## Checking your work

- Build: `cd win && dotnet build src/PhotoMerge.App 2>&1 | grep -E " error " | sed 's/\[.*//' | sort -u`.
  Other people are porting other view files at the same time; fix every error in *your* files.
  Views you call that belong to someone else exist as stubs with the right signatures.
- Look at it. This renders the window off-screen to a PNG you can open with the Read tool:
  ```
  S=<your scratch folder>
  PM_CATALOG=$S/known.sqlite PM_DEBUG=1 <env> dotnet run --project src/PhotoMerge.App --no-build -- --shot $S/<yourname>-1.png 4 [width height]
  ```
  `$S/known.sqlite` is a ready catalog of a small synthetic library (42 files: duplicates,
  an edited copy to decide, worked-out places, a contradicted time zone, unclear days,
  Live Photos, videos). **Copy it to your own file first** (`cp $S/known.sqlite $S/<yourname>.sqlite`)
  and use the copy, so several people do not write to one catalog. Environment:
  `PM_ADVANCED=1 PM_TAB=sources|groups|timeline|decisions|fill|dials|write` opens an advanced
  pane; `PM_ADVANCED=0 PM_STEP=add|duplicates|places|save` a guided step; `PM_DARK=1` dark mode;
  `PM_HELP=inline` shows Help in the main window. To capture a state that needs a click
  (an expanded row, a sheet's content, a selected tab), register a hook while building —
  `Views.DevActions["name"] = () => { … };` — and run with `PM_SHOT_DO=name`; the action runs
  after the window has settled and the picture is taken about two seconds later. Keep such
  hooks only if they are tiny; they are a development aid. `PM_DEBUG=1` prints binding errors
  ("ui update failed") to stderr — there must be none.
  Check light and dark, and that nothing is clipped, overlapping, or left unwrapped.
