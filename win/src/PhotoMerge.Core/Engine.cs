using System.Text.Json;

namespace PhotoMerge;

/// Which advanced pane is showing.
public enum Tab { Sources, Groups, Timeline, Decisions, Fill, Dials, Write }

public static class TabInfo
{
    public static readonly Tab[] AllCases = { Tab.Sources, Tab.Groups, Tab.Timeline, Tab.Decisions, Tab.Fill, Tab.Dials, Tab.Write };

    public static string RawValue(this Tab t) => t switch
    {
        Tab.Sources => "Sources", Tab.Groups => "Duplicates", Tab.Timeline => "Dates & places",
        Tab.Decisions => "Decisions", Tab.Fill => "Fill in", Tab.Dials => "Settings", _ => "Clean library",
    };

    public static string Icon(this Tab t) => t switch
    {
        Tab.Sources => "folder", Tab.Groups => "square.on.square", Tab.Timeline => "calendar.badge.clock",
        Tab.Decisions => "questionmark.bubble", Tab.Write => "square.and.arrow.down.on.square",
        Tab.Fill => "square.and.pencil", _ => "slider.horizontal.3",
    };
}

/// A few yes/no preferences kept between launches, beside the catalog.
public static class Prefs
{
    private static readonly object gate = new();
    private static Dictionary<string, bool>? values;
    private static string File => Path.Combine(Platform.AppDataDir(), "preferences.json");

    private static Dictionary<string, bool> Load()
    {
        if (values != null) return values;
        try { values = JsonSerializer.Deserialize<Dictionary<string, bool>>(System.IO.File.ReadAllText(File)); } catch { }
        return values ??= new();
    }

    public static bool Bool(string key) { lock (gate) return Load().GetValueOrDefault(key); }

    public static void Set(string key, bool value)
    {
        lock (gate)
        {
            Load()[key] = value;
            try
            {
                Directory.CreateDirectory(Platform.AppDataDir());
                System.IO.File.WriteAllText(File, JsonSerializer.Serialize(values));
            }
            catch { }
        }
    }
}

/// One undo history for every choice (NSUndoManager's behaviour: an action
/// registered while undoing becomes the redo, and the other way round).
public sealed class UndoStack
{
    private readonly List<(string Name, Action Run)> undo = new(), redo = new();
    private bool undoing, redoing;
    public int Levels { get; set; } = 50;

    public void Register(string name, Action run)
    {
        if (undoing) { redo.Add((name, run)); return; }
        if (!redoing) redo.Clear();
        undo.Add((name, run));
        if (undo.Count > Levels) undo.RemoveAt(0);
    }

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public string UndoActionName => undo.Count > 0 ? undo[^1].Name : "";
    public string RedoActionName => redo.Count > 0 ? redo[^1].Name : "";

    public void Undo()
    {
        if (undo.Count == 0) return;
        var (_, run) = undo[^1]; undo.RemoveAt(undo.Count - 1);
        undoing = true;
        try { run(); } finally { undoing = false; }
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        var (_, run) = redo[^1]; redo.RemoveAt(redo.Count - 1);
        redoing = true;
        try { run(); } finally { redoing = false; }
    }
}

/// Orchestrates scan → extract → cluster, reporting progress as it goes.
///
/// Everything here is read and changed on the UI thread only; work runs on
/// background tasks and comes back through `Dispatch`. `Changed` fires after
/// every change the window should show.
public sealed class Engine
{
    /// How to get onto the UI thread. The app sets this; tests leave it inline.
    public static Action<Action> Dispatch = a => a();

    /// Something the window shows has changed.
    public event Action? Changed;

    private void Touch() => Changed?.Invoke();

    /// Run on the UI thread, then tell the window.
    private void Main(Action a) => Dispatch(() => { a(); Touch(); });

    private Task<T> MainValue<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        Dispatch(() => { try { tcs.SetResult(f()); } catch (Exception e) { tcs.SetException(e); } });
        return tcs.Task;
    }

    public sealed record ProgressState
    {
        public string Stage { get; set; } = "idle";
        public int Done { get; set; }
        public int Total { get; set; }
        public string Detail { get; set; } = "";
        public bool Running { get; set; }
        public double Fraction => Total > 0 ? (double)Done / Total : 0;
    }

    public sealed record StatsState
    {
        public int Files, Images, Videos;
        public int Assets, Duplicates;
        public long WastedBytes;
        public int Dated, Zoned, Located;
        public int InferredPlace, GuessedTime;
        public int PctDated => Assets > 0 ? Dated * 100 / Assets : 0;
        public int PctZoned => Assets > 0 ? Zoned * 100 / Assets : 0;
        public int PctLocated => Assets > 0 ? Located * 100 / Assets : 0;
    }

    public ProgressState Progress = new();
    public StatsState Stats = new();
    public List<string> Sources = new();
    public List<Group> Groups = new();
    public int Radius = 4;
    /// Which pane is showing. On the model so the menu bar can move it (Ctrl+1…7).
    public Tab Tab = Tab.Sources;

    // Decisions pane
    public Decisions.Filter DecisionFilter = Decisions.Filter.Inferred;
    public List<Decisions.Row> DecisionRows = new();
    public int DecisionTotal;
    public int? DecisionSelection;
    /// The resolver dials currently in force — what produced the stored result.
    public Resolver.Params Params = new();
    /// Days the resolver could not zone, with the offsets it would offer (PLAN §7.4).
    public List<Resolver.DayBallot> Ballots = new();
    /// Days you settled yourself. Kept visible so every choice can be taken back.
    public List<Settled> SettledDays = new();

    public sealed record Settled(int Day, string Offset, string Label, int Photographs)
    {
        public int Id => Day;
    }

    private Catalog? catalog;
    private Task? task;

    /// Sized to the machine, leaving two cores for the window and the system.
    private static readonly int workers = Ingest.Workers;
    public int WorkerCount => workers;

    /// True while a run is going — nothing else may start one.
    public bool Busy => task != null;

    // MARK: lifecycle

    /// Why the catalog could not be opened, and where it is, for the recovery screen.
    public (string Url, string Why)? CatalogTrouble;

    /// Put the catalog that will not open aside and start a fresh one. Nothing but
    /// the app's own records is affected; the photographs are read again.
    public void StartFreshCatalog()
    {
        if (CatalogTrouble is not { } t) return;
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH-mm-ss'Z'");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var p = t.Url + suffix;
            if (File.Exists(p)) { try { File.Move(p, t.Url + ".broken-" + stamp + suffix); } catch { } }
        }
        CatalogTrouble = null;
        Open();
    }

    private static string? Env(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(v) ? null : v;
    }

    public void Open()
    {
        if (catalog != null) return;
        // dev aid: PM_CATALOG=/path/c.sqlite opens another catalog, so the flow can be
        // looked at on a test collection without touching the real one.
        var url = Env("PM_CATALOG") ?? Path.Combine(Platform.AppDataDir(), "catalog.sqlite");
        try { catalog = new Catalog(url); }
        catch (Exception e)
        {
            // Every method guards `catalog`; this is the one place it is made. A locked,
            // corrupt or unwritable catalog must not crash every launch (review finding 7).
            CatalogTrouble = (url, e.Message);
            Touch();
            return;
        }
        var c = catalog;
        Params = Pipeline.Params(c); Radius = Pipeline.Radius(c);
        // dev aid: PM_TAB=write opens on a pane without any input
        if (Env("PM_TAB") is { } tabName)
            foreach (var t in TabInfo.AllCases) if (string.Equals(t.ToString(), tabName, StringComparison.OrdinalIgnoreCase)) Tab = t;
        RefreshSources();
        RefreshStats();
        RefreshBreakdown();
        LoadGroups();          // a previous run's findings are already in the catalog
        LoadReview();
        LoadAct();
        LoadAudit();
        LoadRules();
        LoadAcks();
        LoadFill();
        LoadTidy();
        if (Stats.Assets > 0 && Step == Guide.Step.Add) Step = Guide.Step.Duplicates;
        // dev aid: PM_ANALYSE=1 starts reading at launch, as pressing Read them would.
        if (Env("PM_ANALYSE") != null) { Step = Guide.Step.Add; Analyse(); }
        // dev aid: PM_SAVE=1 starts the save at launch, as pressing Write merged copy
        // would — a copy only, into the destination already chosen; never a move.
        if (Env("PM_SAVE") == "1" && OutputRoot != null && !ActMode.Move) Dispatch(StartWrite);
        // dev aid, like PM_TAB: PM_STEP=save
        if (Env("PM_STEP") is { } stepName)
            foreach (var s in Guide.StepAllCases) if (string.Equals(s.ToString(), stepName, StringComparison.OrdinalIgnoreCase)) Step = s;
        if (StaleChoices(c))
        {
            // The stored resolution credits a choice that no longer exists — the
            // catalog was edited from outside, or copied from another machine.
            // Stage 4 is cheap and derived, so rebuild it rather than display a lie.
            Reresolve();
        }
        else LoadBallots();     // a previous run's open questions are still open
        Touch();
    }

    public void AddSource(string path)
    {
        if (catalog is not { } c) return;
        // A Photos library (on a Mac drive) is a package; its photographs are in originals/.
        if (Paths.Ext(path) == "photoslibrary") path = Paths.Join(path, "originals");
        path = path.Length > 3 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("INSERT OR IGNORE INTO source(path, added_at) VALUES(?,?);");
            st.Bind(1, path).Bind(2, Clock.Now()).Done();
        });
        RefreshSources();
        Touch();
    }

    public void RemoveAll()
    {
        if (catalog is not { } c) return;
        c.TryTransaction(() =>
        {
            // everything derived from the files goes with them; a manifest or trash row
            // left behind would attach to an unrelated new file with a reused id
            c.Run("DELETE FROM output; DELETE FROM trashed; DELETE FROM resolution; DELETE FROM pair; "
                + "DELETE FROM member; DELETE FROM cluster; DELETE FROM file; DELETE FROM source;");
        });
        Groups = new();
        RefreshSources(); RefreshStats();
        Touch();
    }

    /// Stop at the next batch boundary. The task is kept until it has actually
    /// finished — worker threads are still writing their last batch — so a new run
    /// cannot start on top of a stopping one.
    public void Cancel()
    {
        stop.Set();
        Progress.Stage = "stopping";
        Touch();
    }
    private Ingest.Stop stop = new();

    // MARK: the run

    /// `keepNotice`: the rescan after a move or an undo keeps what that run reported —
    /// it used to be replaced by "Nothing was written", right after 1122 files moved.
    public void Analyse(bool keepNotice = false)
    {
        if (catalog is not { } c || task != null) return;
        Progress = new ProgressState { Stage = "scanning", Running = true };
        if (!keepNotice) Notice = null;
        stop = new Ingest.Stop();
        var stop_ = stop;
        Touch();
        task = Task.Run(async () =>
        {
            Scan(c, stop_);
            if (!stop_.IsSet) await ExtractAll(c, stop_);
            // Group and resolve whatever was read, even after a stop: what is in
            // the catalog is real, and the next run only reads the remainder.
            await Cluster(c);
            ResolveAll(c);
            Main(() =>
            {
                Progress.Running = false;
                Progress.Stage = stop_.IsSet ? "cancelled" : "done";
                task = null;
                // Show the findings, but only if they are still on the pane they
                // started from — never fight their own navigation. Reopening the app
                // must not move them either, which is why this lives here and not
                // in a view watching the group count.
                if (!stop_.IsSet && Tab == Tab.Sources) Tab = Tab.Groups;
                if (!stop_.IsSet && Step == Guide.Step.Add) Step = Guide.Step.Duplicates;
                RefreshSources();
                RefreshStats();
                RefreshBreakdown();
                LoadGroups();
                LoadBallots();
                LoadDecisions();
                LoadReview();
                LoadAudit();
                LoadFill();
                LoadTidy();
                LoadAct();        // the Save step's counts follow the folders as just read
            });
        });
    }

    // MARK: stages — thin wrappers over `Ingest` and `Pipeline`

    private void Scan(Catalog c, Ingest.Stop stop)
    {
        var r = Ingest.Scan(c, stop: stop, progress: n =>
            Main(() => { Progress.Done = n; Progress.Detail = L($"{n} files"); }));
        Main(() =>
        {
            Progress.Done = r.Seen; Progress.Total = r.Seen;
            if (r.Unavailable.Count > 0)
            {
                Notice = L($"Skipped {r.Unavailable.Count} source{(r.Unavailable.Count == 1 ? "" : "s")} that could not be found — an unplugged drive? Nothing from {(r.Unavailable.Count == 1 ? "it" : "them")} was forgotten.");
            }
            if (r.Denied.Count > 0)
            {
                Notice = L($"Windows did not let PhotoMerge read {Paths.FileName(r.Denied[0])}. Check the folder's permissions (right-click → Properties → Security), then read again.");
            }
            else if (r.Unreadable.Count > 0)
            {
                var n = r.Unreadable.Count;
                Notice = L($"{n} folder{(n == 1 ? "" : "s")} could not be opened ({Paths.FileName(r.Unreadable[0])}{(n == 1 ? "" : " and others")}). What was known of the photos inside is kept; nothing is removed.");
            }
        });
    }

    /// Read everything not yet read. Results are committed batch by batch, and
    /// groups are rebuilt every few seconds while it runs, so the first duplicates
    /// appear long before the last file is read (PLAN §4).
    private async Task ExtractAll(Catalog c, Ingest.Stop stop)
    {
        Main(() => { Progress.Stage = "reading"; Progress.Done = 0; Progress.Total = 0; });
        var reading = new Ingest.Stop();          // set when extraction ends, to end the refresher
        var refresher = Task.Run(async () =>
        {
            var last = 0;
            var interval = 6.0;
            while (!reading.IsSet)
            {
                for (var waited = 0.0; waited < interval && !reading.IsSet; waited += 0.25) await Task.Delay(250);
                if (reading.IsSet) break;
                var now = c.ScalarInt("SELECT COUNT(*) FROM file WHERE state='extracted';");
                if (now <= last) continue;
                last = now;
                var t0 = Clock.Now();
                var radius = await MainValue(() => Radius);
                try { Pipeline.Cluster(c, radius: radius); } catch { }
                try { Pipeline.Resolve(c); } catch { }
                // never spend more than a fifth of the time regrouping
                var took = Clock.Now() - t0;
                interval = Math.Max(6, took * 5);
                Main(() => { RefreshStats(); RefreshSources(); LoadGroups(); LoadReview(); });
            }
        });
        var lastTick = 0.0;
        Ingest.Extract(c, workers: workers, stop: stop, progress: (done, total) =>
        {
            // a batch per worker can land at once; a handful of updates a second is plenty
            var now = Clock.Now();
            if (done < total && now - lastTick < 0.1) return;
            lastTick = now;
            Main(() => { Progress.Done = done; Progress.Total = total; });
        });
        reading.Set();
        await refresher;
    }

    /// Files found but not yet read — an interrupted run, waiting to be resumed.
    public int Unread => catalog?.ScalarInt("SELECT COUNT(*) FROM file WHERE state='scanned';") ?? 0;
    public int Unreadable => catalog?.ScalarInt("SELECT COUNT(*) FROM file WHERE state='failed';") ?? 0;

    /// Identity cascade, most certain first (PLAN §7.1) — the same code the tests
    /// run, via `Pipeline`. Never re-implement a stage here.
    private async Task Cluster(Catalog c)
    {
        Main(() => { Progress.Stage = "grouping"; Progress.Done = 0; Progress.Total = 0; });
        var radius = await MainValue(() => Radius);
        Pipeline.SetRadius(c, radius);
        try { Pipeline.Cluster(c, radius: radius); }
        catch (Exception e) { Main(() => Notice = L($"Grouping failed: {e.Message}. The catalog may be full or locked; nothing was lost.")); }
    }

    /// Stage 4 — time, place and zone (PLAN §7.2, §7.3), honouring your choices.
    private void ResolveAll(Catalog c)
    {
        Main(() => { Progress.Stage = "resolving"; Progress.Done = 0; Progress.Total = 0; });
        Pipeline.Resolution res;
        try { res = Pipeline.Resolve(c); }
        catch (Exception e) { Main(() => Notice = L($"Working out dates and places failed: {e.Message}. Nothing was lost.")); return; }
        // Whatever is still unzoned becomes a ballot for the person to settle.
        var bs = Resolver.Ballots(res.Inputs, res.Resolved);
        Main(() => Ballots = bs);
    }

    // MARK: what you chose

    /// Rebuild the ballots from what is already stored, without re-resolving. A
    /// previous run's open questions are still open when the app is reopened.
    public void LoadBallots()
    {
        if (catalog is not { } c) return;
        Task.Run(() =>
        {
            var resolved = new List<Resolver.Resolved>();
            using (var st = c.TryPrepare("""
                SELECT cluster_id, local_time, time_source, utc_offset, zone_source,
                       lat, lon, place_source, instant FROM resolution;
                """))
            {
                while (st != null && st.Step())
                {
                    resolved.Add(new Resolver.Resolved
                    {
                        ClusterID = st.Int(0), LocalTime = st.Text(1),
                        TimeSource = st.Text(2) ?? "none", UtcOffset = st.Text(3),
                        ZoneSource = st.Text(4) ?? "none",
                        Lat = st.DoubleOrNull(5), Lon = st.DoubleOrNull(6),
                        PlaceSource = st.Text(7) ?? "none", Instant = st.DoubleOrNull(8),
                    });
                }
            }
            if (resolved.Count == 0) return;
            var bs = Resolver.Ballots(Pipeline.Claims(c), resolved);
            var picked = Pipeline.Picks(c);
            var counts = new Dictionary<int, int>();
            foreach (var r in resolved)
            {
                if (Resolver.DayNumber(r.LocalTime) is not { } d || !picked.ContainsKey(d)) continue;
                counts[d] = counts.GetValueOrDefault(d) + 1;
            }
            var se = picked.Select(p => new Settled(p.Key, p.Value, Resolver.DayLabel(p.Key), counts.GetValueOrDefault(p.Key)))
                           .OrderBy(s => s.Day).ToList();
            Main(() => { Ballots = bs; SettledDays = se; });
        });
    }

    /// True when the stored resolution and the stored choices disagree: a day
    /// credited to a choice that is gone. The catalog was edited from outside, or
    /// copied from another machine.
    private static bool StaleChoices(Catalog c)
    {
        var credited = new HashSet<int>();
        using (var st = c.TryPrepare("SELECT DISTINCT local_time FROM resolution WHERE zone_source = 'you chose it';"))
            while (st != null && st.Step()) { if (Resolver.DayNumber(st.Text(0)) is { } d) credited.Add(d); }
        if (credited.Count == 0) return false;
        var picked = new HashSet<int>();
        using (var st = c.TryPrepare("SELECT day FROM zone_pick;"))
            while (st != null && st.Step()) picked.Add(st.Int(0));
        // A pick may legitimately credit nothing — that day could have gained a real
        // offset since — but a credit with no pick behind it is always wrong.
        return credited.Except(picked).Any();
    }

    /// Record a choice and re-resolve, so it propagates to neighbouring days at once.
    /// Still nothing written outside the catalog.
    public void Choose(int day, string? offset)
    {
        if (catalog is not { } c || Progress.Running) return;
        SnapshotForUndo(offset == null ? L("Take back a timezone") : L("Choose a timezone"));
        c.TryTransaction(() =>
        {
            if (offset != null)
            {
                using var st = c.Prepare("INSERT OR REPLACE INTO zone_pick(day, utc_offset, chosen_at) VALUES(?,?,?);");
                st.Bind(1, day).Bind(2, offset).Bind(3, Clock.Now()).Done();
            }
            else
            {
                using var st = c.Prepare("DELETE FROM zone_pick WHERE day = ?;");
                st.Bind(1, day).Done();
            }
        });
        Reresolve();
    }

    public int PickCount => catalog?.ScalarInt("SELECT COUNT(*) FROM zone_pick;") ?? 0;

    /// Re-run stage 4 only. Fingerprints are unaffected by a timezone choice, so
    /// there is no reason to make the person wait for a full pass.
    public void Reresolve()
    {
        if (catalog is not { } c || task != null) return;
        Progress = new ProgressState { Stage = "resolving", Running = true };
        Touch();
        task = Task.Run(() =>
        {
            ResolveAll(c);
            Main(() =>
            {
                Progress.Running = false;
                Progress.Stage = "done";
                task = null;
                RefreshStats(); RefreshBreakdown(); LoadGroups();
                LoadBallots(); LoadDecisions(); LoadAudit(); LoadFill();
                if (Tab == Tab.Dials || !Advanced) LoadDialPreviews();
            });
        });
    }

    // MARK: decisions

    public void LoadDecisions()
    {
        if (catalog is not { } c) return;
        var (rows, total) = Decisions.List(c, DecisionFilter);
        DecisionRows = rows; DecisionTotal = total;
        // A selection outside the filtered list is kept: `inspect` jumps straight to
        // an asset, and the detail loads it by id whether or not the list shows it.
        if (DecisionSelection == null && rows.Count > 0) DecisionSelection = rows[0].Id;
        Touch();
    }

    /// One asset's full chain. A handful of indexed queries — cheap enough per click.
    public Decisions.Asset? Asset(int clusterID) => catalog is { } c ? Decisions.Load(c, cluster: clusterID) : null;

    /// Jump from anywhere to the chain for one asset.
    public void Inspect(int clusterID)
    {
        DecisionSelection = clusterID;
        Advanced = true;
        Tab = Tab.Decisions;
        Touch();
    }

    // MARK: boundary cases

    public sealed record ReviewPair
    {
        public sealed record Side(int Id, string Path, int W, int H, long Bytes, string? CapturedAt)
        {
            /// A video's length; null for a still.
            public double? Seconds { get; init; } = null;
            public bool HasCamera { get; init; } = false;
            public string? Mime { get; init; } = null;
            /// The same test the cascade applies when it picks the copy to keep.
            public bool FirstHand => new Clusterer.Item { Id = 0, Sha = null, Pixel = null, Dhash = null, Bytes = 0, Width = 0, Height = 0, Mime = Mime }.FirstHand;
        }
        public bool IsVideo => A.Seconds != null;
        public Side A { get; init; } = null!;
        public Side B { get; init; } = null!;
        public int Distance { get; init; }
        public Clusterer.Pair.Outcome Outcome { get; init; }
        public double? MaeHi { get; init; }
        public double? MaeLo { get; init; }
        public string Id => $"{A.Id}-{B.Id}";
        public bool Decided => Outcome == Clusterer.Pair.Outcome.YouSame || Outcome == Clusterer.Pair.Outcome.YouDifferent;
    }

    /// Pairs the machine would not decide, and pairs a person already has.
    public List<ReviewPair> ReviewPairs = new();

    public void LoadReview()
    {
        if (catalog is not { } c) return;
        var @out = new List<ReviewPair>();
        using (var st = c.TryPrepare("""
            SELECT p.a, p.b, p.distance, p.outcome, p.mae_hi, p.mae_lo,
                   fa.path, fa.width, fa.height, fa.size, fa.captured_at,
                   fb.path, fb.width, fb.height, fb.size, fb.captured_at,
                   fa.kind = 'video', fa.duration, fb.duration,
                   COALESCE(fa.make, fa.model) IS NOT NULL, lower(fa.mime),
                   COALESCE(fb.make, fb.model) IS NOT NULL, lower(fb.mime)
            FROM pair p JOIN file fa ON fa.id = p.a JOIN file fb ON fb.id = p.b
            WHERE p.outcome IN ('variant', 'youSame', 'youDifferent')
            ORDER BY CASE p.outcome WHEN 'variant' THEN 0 ELSE 1 END, p.mae_hi;
            """))
        {
            while (st != null && st.Step())
            {
                if (Clusterer.OutcomeFrom(st.Text(3)) is not { } o) continue;
                @out.Add(new ReviewPair
                {
                    A = new(st.Int(0), st.Text(6) ?? "", st.Int(7), st.Int(8), st.Long(9), st.Text(10))
                    {
                        Seconds = st.Int(16) != 0 && !st.IsNull(17) ? st.Double(17) : null,
                        HasCamera = st.Int(19) != 0, Mime = st.Text(20),
                    },
                    B = new(st.Int(1), st.Text(11) ?? "", st.Int(12), st.Int(13), st.Long(14), st.Text(15))
                    {
                        Seconds = st.Int(16) != 0 && !st.IsNull(18) ? st.Double(18) : null,
                        HasCamera = st.Int(21) != 0, Mime = st.Text(22),
                    },
                    Distance = st.Int(2), Outcome = o,
                    MaeHi = st.DoubleOrNull(4), MaeLo = st.DoubleOrNull(5),
                });
            }
        }
        ReviewPairs = @out;
    }

    /// Keep `file` for this group — or, with null, go back to the app's own choice.
    public void Keep(int? file, Group group)
    {
        if (catalog is not { } c || Progress.Running) return;
        SnapshotForUndo(L("Choose the copy to keep"));
        Pipeline.Keep(c, file, siblings: group.Files.Select(f => f.Id).ToList());
        Regroup();
    }

    /// Record a verdict (or withdraw it with null) and regroup at once.
    public void Decide(ReviewPair pair, bool? same)
    {
        DebugLog(() => $"decide {pair.Id} same={same} running={Progress.Running}");
        if (catalog is not { } c || Progress.Running) return;
        SnapshotForUndo(same == null ? L("Undo a verdict") : same.Value ? L("Treat as one photo") : L("Keep as separate photos"));
        Pipeline.Decide(c, pair.A.Id, pair.B.Id, same: same);
        Regroup();
    }

    /// Group and resolve again without rescanning: fingerprints are unaffected by
    /// a verdict or a dial, so there is no reason to make anyone wait for a scan.
    public void Regroup()
    {
        if (catalog is not { } c || task != null) return;
        RefreshSources();
        Progress = new ProgressState { Stage = "grouping", Running = true };
        Notice = null;
        Touch();
        task = Task.Run(async () =>
        {
            await Cluster(c);
            ResolveAll(c);
            Main(() =>
            {
                Progress.Running = false;
                Progress.Stage = "done";
                task = null;
                RefreshStats(); RefreshBreakdown(); LoadGroups();
                LoadBallots(); LoadDecisions(); LoadReview(); LoadAudit(); LoadFill(); LoadTidy();
                if (Tab == Tab.Dials || !Advanced) LoadDialPreviews();
            });
        });
    }

    // MARK: dials, previewed before applied (PLAN §8)

    public static readonly int[] RadiusChoices = { 0, 2, 4, 6, 8 };
    public Preview.RadiusResult? RadiusPreview;
    public Resolver.Params DraftParams = new();
    public Preview.PlaceResult? PlacePreview;
    private List<Resolver.Input> previewInputs = new();
    private List<Resolver.Resolved> previewCurrent = new();
    private Dictionary<int, string> previewPicks = new();
    private int placeGeneration;

    /// Load what the previews need, once per visit to Dials. Nothing is written.
    public void LoadDialPreviews()
    {
        if (catalog is not { } c || Progress.Running) return;
        DraftParams = Params with { };
        RadiusPreview = null; PlacePreview = null;
        Touch();
        Task.Run(() =>
        {
            var inputs = Pipeline.Claims(c);
            var picks = Pipeline.Picks(c);
            var current = Resolver.Resolve(inputs, picks: picks, @params: Pipeline.Params(c)).Out;
            Main(() =>
            {
                previewInputs = inputs; previewCurrent = current; previewPicks = picks;
                PreviewPlaces();
            });
            var items = Pipeline.ImageItems(c);
            var pv = Preview.Radii(items, RadiusChoices, decisions: Pipeline.Decisions(c, items.Select(i => (i.Id, i.Sha)).ToList()));
            Main(() => RadiusPreview = pv);
        });
    }

    /// Re-run on every change of a place dial; the latest one wins.
    public void PreviewPlaces()
    {
        var generation = ++placeGeneration;
        var (inputs, current, picks, draft) = (previewInputs, previewCurrent, previewPicks, DraftParams with { });
        if (inputs.Count == 0) return;
        Task.Run(() =>
        {
            var r = Preview.Places(inputs, picks: picks, current: current, candidate: draft);
            Main(() => { if (generation == placeGeneration) PlacePreview = r; });
        });
    }

    public void ApplyRadius(int r)
    {
        if (r == Radius) return;
        SnapshotForUndo(L("Change matching"));
        Radius = r;
        Regroup();
    }

    public void ApplyPlaces()
    {
        if (catalog is not { } c || DraftParams == Params) return;
        SnapshotForUndo(L("Change place settings"));
        Pipeline.SetParams(c, DraftParams);
        Params = DraftParams with { };
        Reresolve();
    }

    /// Paths for sample thumbnails — single indexed lookups.
    public string? PathOfFile(int id)
    {
        if (catalog is not { } c) return null;
        using var st = c.TryPrepare("SELECT path FROM file WHERE id = ?;");
        if (st == null) return null;
        st.Bind(1, id);
        return st.Step() ? st.Text(0) : null;
    }

    public string? PathOfCluster(int id)
    {
        if (catalog is not { } c) return null;
        using var st = c.TryPrepare("SELECT f.path FROM member m JOIN file f ON f.id = m.file_id WHERE m.cluster_id = ? AND m.role = 'canonical';");
        if (st == null) return null;
        st.Bind(1, id);
        return st.Step() ? st.Text(0) : null;
    }

    // MARK: writing a merged copy (ROADMAP v1.1)

    public string? OutputRoot;
    public Act.Options ActOptions = new();
    public Act.Summary? ActSummary;
    public Act.Report? ActReport;
    public string? ActError;
    public int WrittenCount;
    /// Copy, or move — and if move, how originals leave. Stored with the catalog.
    public Act.Mode ActMode = Act.Mode.Copy;
    /// Room the save needs at the destination, and room there is.
    public (long Need, long Free) ActSpace = (0, 0);
    /// Another clean library this catalog tracks, when the chosen destination is new.
    public string? ActOtherLibrary;
    /// The person has said the other library may be let go.
    public bool ActReplacing = false;
    /// The last save, as it began: where, how, and what it left out — for the
    /// results card when it ends (the catalog changes under a move).
    public (string Root, Act.Mode Mode, int LeftOut, long LeftOutBytes)? LastSave;
    /// What a move would take out of the source folders first.
    public (int Identical, int LookAlikes, long Bytes, long LookAlikeBytes, int InPhotos) MoveExtras = (0, 0, 0, 0, 0);

    public void LoadAct()
    {
        if (catalog is not { } c) return;
        OutputRoot = c.Setting("output_root") is { } r ? Act.CanonicalRoot(r) : null;
        if (c.Setting("act_mode") is { } jm && ParseMode(jm) is { } m)
        {
            ActMode = m with { LookAlikes = false };        // asked for each time, never remembered
        }
        if (c.Setting("act_options") is { } j && ParseOptions(j) is { } o) ActOptions = o;
        RefreshActSummary();
    }

    private static Act.Options? ParseOptions(string json)
    {
        try { return JsonSerializer.Deserialize<Act.Options>(json); } catch { return null; }
    }

    private static Act.Mode? ParseMode(string json)
    {
        try { return JsonSerializer.Deserialize<Act.Mode>(json); } catch { return null; }
    }

    public void RefreshActSummary()
    {
        if (catalog is not { } c) return;
        var opts = ActOptions with { };
        WrittenCount = OutputRoot is { } root
            ? c.ScalarInt($"SELECT COUNT(*) FROM output WHERE state='verified' AND root='{root.Replace("'", "''")}';")
            : 0;
        ActError = null; ActOtherLibrary = null;
        var mode = ActMode with { };
        if (OutputRoot is { } r)
        {
            try
            {
                try { Act.Check(c, root: r, replacing: ActReplacing); }
                catch (Act.Refusal.OtherLibrary other) { ActOtherLibrary = other.A; }
                ActSpace = Act.Space(c, root: r, options: opts, mode: mode, workers: workers);
                if (ActSpace.Need > ActSpace.Free)
                {
                    if (mode.Move) throw new Act.Refusal.NoSpaceToMove(ActSpace.Need, ActSpace.Free, viaTrash: mode.Removal == Act.Removal.Trash);
                    throw new Act.Refusal.NoSpace(ActSpace.Need, ActSpace.Free);
                }
            }
            catch (Exception e) { ActError = e.Message; }
        }
        var tp = Tidy.PlanValue(c, rewriting: true);
        var same = tp.Candidates.Where(x => x.Identical).ToList();
        var alike = tp.Candidates.Where(x => !x.Identical).ToList();
        MoveExtras = (same.Count, alike.Count, same.Sum(x => x.Bytes), alike.Sum(x => x.Bytes), tp.InPhotosLibrary);
        Touch();
        Task.Run(() =>
        {
            var sm = Act.SummaryValue(c, options: opts);
            Main(() => ActSummary = sm);
        });
    }

    public void SetActOptions(Act.Options o)
    {
        ActOptions = o;
        catalog?.SetSetting("act_options", JsonSerializer.Serialize(o));
        RefreshActSummary();
    }

    public void SetActMode(Act.Mode m)
    {
        ActMode = m;
        catalog?.SetSetting("act_mode", JsonSerializer.Serialize(m));
        RefreshActSummary();
    }

    /// Let the other clean library go: its files stay, its record is dropped when the
    /// next save starts.
    public void ReplaceLibrary() { ActReplacing = true; RefreshActSummary(); }

    /// The folder the person chose for the merged copy.
    public void SetDestination(string path)
    {
        if (catalog is not { } c) return;
        OutputRoot = Act.CanonicalRoot(path);
        c.SetSetting("output_root", OutputRoot);
        ActReplacing = false;
        RefreshActSummary();
    }

    /// PM_TRASH: a folder standing in for the Recycle Bin, so the app's own Recycle Bin
    /// path can be tried on a test library without touching the real one. Unset, the
    /// real Recycle Bin.
    public static readonly string? TestTrash = Env("PM_TRASH");

    public static string TrashItem(string u)
    {
        if (TestTrash is not { } t) return Tidy.SystemTrashItem(u);
        var dest = Paths.Join(t, Paths.FileName(u));
        var n = 1;
        while (File.Exists(dest) || Directory.Exists(dest))
        {
            n += 1; dest = Paths.Join(t, $"{Paths.Stem(u)} {n}.{Paths.Ext(u)}");
        }
        File.Move(u, dest, overwrite: false); return dest;
    }

    public static string? TrashFolder(string u) => TestTrash ?? Tidy.SystemTrash(u);

    public void StartWrite()
    {
        if (catalog is not { } c || OutputRoot is not { } root || task != null || ActError != null
            || !(ActOtherLibrary == null || ActReplacing)) return;
        Progress = new ProgressState { Stage = ActMode.Move ? "moving" : "writing", Running = true };
        Notice = null; ActReport = null;
        LastSave = (root, ActMode with { }, Stats.Duplicates, Stats.WastedBytes);
        stop = new Ingest.Stop();
        var (stop_, opts, mode, replacing) = (stop, ActOptions with { }, ActMode with { }, ActReplacing);
        Touch();
        task = Task.Run(() =>
        {
            Act.Report? report = null;
            string? err = null;
            try
            {
                report = Act.Run(c, root: root, options: opts, mode: mode, replacing: replacing,
                                 workers: workers, stop: stop_,
                                 trash: TrashItem, trashFolder: TrashFolder,
                                 progress: (d, t) => Main(() => { Progress.Done = d; Progress.Total = t; }));
            }
            catch (Exception e) { err = e.Message; }
            Main(() =>
            {
                Progress.Running = false;
                Progress.Stage = stop_.IsSet ? "cancelled" : "written";
                task = null;
                ActReport = report; ActError = err;
                ActReplacing = false;
                ActMode = ActMode with { LookAlikes = false };          // asked for each run, never carried over
                if (report is { } r && mode.Move)
                {
                    var n = r.Written + r.Moved;
                    var gone = r.Extras.Moved + r.Released;
                    var t = L($"Moved {n} photo{(n == 1 ? "" : "s")} into {Paths.FileName(root)}");
                    if (gone > 0)
                    {
                        t += mode.Removal == Act.Removal.Trash ? L($"; {gone} original{(gone == 1 ? "" : "s")} and extra copies are in the Recycle Bin")
                                                               : L($"; removed {gone} original{(gone == 1 ? "" : "s")} and extra copies ({ByteString(r.Extras.Bytes + r.ReleasedBytes)})");
                    }
                    if (r.Parked > 0) t += L($"; {r.Parked} look-alike{(r.Parked == 1 ? "" : "s")} moved to “{Paths.FileName(r.ParkFolder ?? "")}” for you to check");
                    if (r.Extras.Left > 0) t += L($"; {r.Extras.Left} look-alike{(r.Extras.Left == 1 ? "" : "s")} left where they are");
                    if (r.LeftInPhotos > 0) t += L($"; {r.LeftInPhotos} copied from your Photos library, which is never changed");
                    if (r.Failed > 0) t += L($" — {r.Failed} could not be written and stay where they were");
                    if (r.NotReleased > 0) t += L($"; {r.NotReleased} original{(r.NotReleased == 1 ? "" : "s")} could not be removed");
                    Notice = t + L(".");
                }
                else if (report is { } w)
                {
                    Notice = L($"Wrote {w.Written} verified file{(w.Written == 1 ? "" : "s")} to {Paths.FileName(root)}")
                        + (w.Failed > 0 ? L($" — {w.Failed} could not be written") : "")
                        + (w.HeldBack > 0 ? L($"; {w.HeldBack} earlier cop{(w.HeldBack == 1 ? "y is" : "ies are")} kept until the replacement can be written") : "")
                        + L($". Your originals were not touched.");
                }
                RefreshActSummary();
                // the folders have changed under the catalog: read them again
                if (report is { } rr && mode.Move && rr.Moved + rr.Released + rr.Extras.Moved > 0) { LoadTidy(); Analyse(keepNotice: true); }
            });
        });
    }

    /// Remove the merged copy — only files still exactly as written.
    public void UndoWrite()
    {
        if (catalog is not { } c || OutputRoot is not { } root) return;
        // a run still going (the rescan Tidy starts, say) is waited for, not ignored
        if (task != null) { WhenIdle(UndoWrite); return; }
        Progress = new ProgressState { Stage = "removing", Running = true };
        stop = new Ingest.Stop();
        var stop_ = stop;
        Touch();
        task = Task.Run(() =>
        {
            var u = Act.Undo(c, root: root, stop: stop_, progress: (d, t) => Main(() => { Progress.Done = d; Progress.Total = t; }));
            Main(() =>
            {
                Progress.Running = false; Progress.Stage = "done"; task = null;
                Notice = L($"Removed {u.Removed} written file{(u.Removed == 1 ? "" : "s")}")
                    + (u.KeptChanged > 0 ? L($"; kept {u.KeptChanged} you have changed since") : "")
                    + (u.MovedBack > 0 ? L($"; moved {u.MovedBack} back where {(u.MovedBack == 1 ? "it" : "they")} came from") : "")
                    + (u.OnlyCopies > 0 ? L($"; kept {u.OnlyCopies} whose originals are gone — put them back from the Recycle Bin, then Undo again") : "")
                    + (u.Unparked > 0 ? L($"; {u.Unparked} look-alike{(u.Unparked == 1 ? "" : "s")} put back") : "")
                    + (u.StillParked > 0 ? L($"; {u.StillParked} look-alike{(u.StillParked == 1 ? " stays" : "s stay")} in the folder beside the library") : "") + L(".");
                ActReport = null;
                RefreshActSummary();
                if (u.MovedBack + u.Unparked > 0) Analyse(keepNotice: true);
            });
        });
    }

    // MARK: undo — one history for every choice

    public readonly UndoStack UndoManager = new();

    /// Call before any action that changes a decision. Undo restores exactly this.
    public void SnapshotForUndo(string name)
    {
        if (catalog is not { } c) return;
        Snapshot before;
        try { before = Snapshot.Take(c); }
        catch
        {
            Notice = L($"Could not record the state before “{name}”, so Ctrl+Z will not undo it. The catalog may be locked or full.");
            return;
        }
        UndoManager.Register(name, () => Restore(before, name));
    }

    private void Restore(Snapshot snap, string name)
    {
        if (catalog is not { } c) return;
        try { var now = Snapshot.Take(c); UndoManager.Register(name, () => Restore(now, name)); } catch { }   // becomes redo
        snap.Apply(c);
        Params = Pipeline.Params(c); Radius = Pipeline.Radius(c);
        LoadAcks(); LoadRules(); RefreshSources(); LoadAct();
        Notice = L($"Undid: {name}");
        // wait for a run in progress, then rebuild what the decisions produce
        if (task == null) Regroup(); else WhenIdle(Regroup);
        Touch();
    }

    public void Undo() { UndoManager.Undo(); Touch(); }
    public void Redo() { UndoManager.Redo(); Touch(); }

    /// Run `then` on the UI thread once the running task, if any, has finished (review round 2, R13).
    public void WhenIdle(Action then)
    {
        Task.Run(async () =>
        {
            while (await MainValue(() => task != null)) await Task.Delay(200);
            Main(then);
        });
    }

    // MARK: tidy in place

    public Tidy.Plan TidyPlan = new();
    public int Tidied;

    public void LoadTidy()
    {
        if (catalog is not { } c) return;
        TidyPlan = Tidy.PlanValue(c);
        Tidied = c.ScalarInt("SELECT COUNT(*) FROM trashed;");
    }

    /// Tidy reads every duplicate and its kept copy to be sure of them; on a real
    /// library that is minutes of disk work, so it runs in the background with
    /// progress, and the window stays alive (review finding 8).
    /// `only`: the extras of one group (its own button); null for every group.
    public void TidyNow(HashSet<int>? only = null)
    {
        if (catalog is not { } c || task != null) return;
        Progress = new ProgressState { Stage = "tidying", Running = true };
        // Stop is honoured between files (audit R20: the bar said "stopping" and the
        // run went on to the end). What has been moved stays moved, and can be put back.
        stop = new Ingest.Stop();
        var stop_ = stop;
        Touch();
        task = Task.Run(() =>
        {
            var r = Tidy.Run(c, only: only, stop: stop_, trash: TrashItem, trashFolder: TrashFolder,
                             progress: (d, t) => Main(() => { Progress.Done = d; Progress.Total = t; }));
            Main(() =>
            {
                Progress.Running = false; Progress.Stage = "done"; task = null;
                Notice = (stop_.IsSet ? L("Stopped. ") : "")
                    + L($"Moved {r.Moved} extra cop{(r.Moved == 1 ? "y" : "ies")} ({ByteString(r.Bytes)}) to the Recycle Bin")
                    + (r.Skipped > 0 ? L($"; left {r.Skipped} that had changed or could not be recycled") : "") + L(". Ctrl+Z puts them back.");
                TidyReasons = r.Reasons.ToList();
                if (r.Moved > 0)
                {
                    // just what this click moved: an earlier tidy is a separate Ctrl+Z
                    var moved = new HashSet<int>(r.MovedIDs);
                    UndoManager.Register(L("Move duplicates to the Recycle Bin"), () => PutBack(only: moved));
                }
                LoadTidy();
                Analyse(keepNotice: true);   // the moved files are gone from their folders: rescan and regroup
            });
        });
    }

    /// Why the last Tidy left some copies where they were.
    public List<string> TidyReasons = new();

    public void PutBack(HashSet<int>? only = null)
    {
        if (catalog is not { } c) return;
        if (task != null) { WhenIdle(() => PutBack(only: only)); return; }
        Progress = new ProgressState { Stage = "restoring", Running = true };
        stop = new Ingest.Stop();
        var stop_ = stop;
        Touch();
        task = Task.Run(() =>
        {
            var r = Tidy.Restore(c, only: only, stop: stop_, trashFolder: TrashFolder);
            Main(() =>
            {
                Progress.Running = false; Progress.Stage = "done"; task = null;
                Notice = L($"Put back {r.Restored} cop{(r.Restored == 1 ? "y" : "ies")}")
                    + (r.Occupied > 0 ? L($"; {r.Occupied} could not go back because a file now has that name") : "")
                    + (r.Missing > 0 ? L($"; {r.Missing} were no longer in the Recycle Bin") : "") + L(".");
                LoadTidy();
                Analyse(keepNotice: true);
            });
        });
    }

    // MARK: the guided path

    public Guide.Step Step = Guide.Step.Add;

    /// dev aid: PM_ADVANCED=0 shows a mode for one launch without touching the
    /// person's saved preference.
    private static readonly bool modeOverridden = Env("PM_ADVANCED") != null;
    private bool advanced = Env("PM_ADVANCED") is { } v ? v == "1" : Prefs.Bool("advanced");

    /// The advanced panes — everything the guided path simplifies away.
    public bool Advanced
    {
        get => advanced;
        set
        {
            if (advanced == value) return;
            advanced = value;
            if (!modeOverridden) Prefs.Set("advanced", value);
            Touch();
        }
    }

    public Dictionary<string, string> Acks = new();
    public (int Either, int Date, int Place) Missing;

    public Guide.Inputs GuideInputs
    {
        get
        {
            var i = new Guide.Inputs();
            i.Duplicates = Stats.Duplicates; i.WastedBytes = Stats.WastedBytes;
            i.EditedCopies = ReviewPairs.Count(p => !p.Decided);
            i.WrongZones = Audit.Count;
            i.WrongZoneDays = Audit.Count(a => Prefix(a.Before, 10) != Prefix(a.After, 10));
            i.UnclearDays = Ballots.Count;
            i.MissingEither = Missing.Either; i.MissingDate = Missing.Date; i.MissingPlace = Missing.Place;
            i.Unreadable = SourceInfos.Sum(s => s.Unreadable);
            i.UnavailableSources = SourceInfos.Count(s => !s.Available);
            return i;
        }
    }

    private static string Prefix(string s, int n) => s.Length <= n ? s : s[..n];

    public List<Guide.Card> Cards => Guide.Cards(GuideInputs);
    public bool IsDone(Guide.Card c) => Acks.TryGetValue(c.KindValue.RawValue(), out var sig) && sig == c.Signature;
    public List<Guide.Card> OpenCards => Cards.Where(c => !IsDone(c)).ToList();

    /// Edited copies the person has not yet said same or different about.
    public int UndecidedEdits => ReviewPairs.Count(p => !p.Decided);
    /// Time & place questions only the person can answer: a time that contradicts its
    /// place, a day whose zone the evidence cannot settle. The step's badge and its
    /// "Worked out for you" tab both show this number.
    public int PlaceQuestions => Audit.Count + Ballots.Count;
    /// Time & place is settled when nothing lacks a date or place, or the person
    /// chose to leave the rest — a choice that lapses if the set of them changes.
    public bool MissingSettled => !OpenCards.Any(c => c.KindValue == Guide.Card.Kind.Missing);
    public void SkipMissing() { if (Cards.FirstOrDefault(c => c.KindValue == Guide.Card.Kind.Missing) is { } c) Acknowledge(c); }
    public void LookAgainAtMissing() { if (Cards.FirstOrDefault(c => c.KindValue == Guide.Card.Kind.Missing) is { } c) Reopen(c); }

    public void LoadAcks()
    {
        if (catalog is not { } c) return;
        using var st = c.TryPrepare("SELECT key, value FROM setting WHERE key LIKE 'ack.%';");
        if (st == null) return;
        var @out = new Dictionary<string, string>();
        while (st.Step())
        {
            var k = st.Text(0) ?? "";
            if (k.Length > 4 && st.Text(1) is { } val) @out[k[4..]] = val;
        }
        Acks = @out;
    }

    public void Acknowledge(Guide.Card card)
    {
        if (catalog is not { } c) return;
        SnapshotForUndo(L($"Mark “{card.Title}” as done"));
        c.SetSetting("ack." + card.KindValue.RawValue(), card.Signature);
        Acks[card.KindValue.RawValue()] = card.Signature;
        Touch();
    }

    public void Reopen(Guide.Card card)
    {
        if (catalog is not { } c) return;
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM setting WHERE key = ?;");
            st.Bind(1, "ack." + card.KindValue.RawValue()).Done();
        });
        Acks.Remove(card.KindValue.RawValue());
        Touch();
    }

    /// "Keep them all": say *different* to every edited copy still undecided.
    public void KeepAllSeparate()
    {
        if (catalog is not { } c || Progress.Running) return;
        SnapshotForUndo(L("Keep edited copies separate"));
        foreach (var p in ReviewPairs.Where(p => !p.Decided)) Pipeline.Decide(c, p.A.Id, p.B.Id, same: false);
        Regroup();
    }

    // MARK: fill in by hand

    public Manual.Filter FillFilter = Manual.Filter.Attention;
    public List<Manual.Row> FillRows = new();
    public List<(double Lat, double Lon, int Uses)> RecentPlaces = new();

    /// Photographs whose place the app worked out, gathered by area (50 km), for
    /// accepting as a group once the odd ones out have been fixed by hand.
    public sealed class PlaceGroup
    {
        public int Id { get; init; }
        public double Lat { get; init; }
        public double Lon { get; init; }
        public List<Manual.Row> Rows { get; init; } = new();
        public string Label => PlaceLabel(Lat, Lon);

        public string Span
        {
            get
            {
                var ts = Rows.Select(r => r.LocalTime).Where(t => t != null).Select(t => t!).OrderBy(t => t, StringComparer.Ordinal).ToList();
                if (ts.Count == 0) return "";
                string da = PrettyDay(ts[0]), db = PrettyDay(ts[^1]);
                return da == db ? da : $"{da} – {db}";
            }
        }

        /// "from the same day ×8 · from a nearby photo ×2"
        public string How
        {
            get
            {
                var tally = new Dictionary<string, int>();
                foreach (var r in Rows)
                {
                    var k = r.PlaceSource.StartsWith("nearest fix", StringComparison.Ordinal) ? L("a nearby photo")
                          : r.PlaceSource.StartsWith("same folder", StringComparison.Ordinal) ? L("the same folder") : L("the same day");
                    tally[k] = tally.GetValueOrDefault(k) + 1;
                }
                return string.Join(" · ", tally.OrderByDescending(t => t.Value).Select(t => L($"from {t.Key} ×{t.Value}")));
            }
        }

        /// What the card shows: a change in any of it rebuilds the card.
        public string Signature => $"{Id}|{Lat}|{Lon}|{string.Join(",", Rows.Select(r => r.Id))}";
    }
    public List<PlaceGroup> PlaceGroups = new();
    public int WorkedOutPlaces => PlaceGroups.Sum(g => g.Rows.Count);

    public void LoadFill()
    {
        if (catalog is not { } c) return;
        FillRows = Manual.Rows(c, FillFilter);
        PlaceGroups = Manual.Areas(Manual.Rows(c, Manual.Filter.WorkedOut)).Select((g, i) =>
        {
            double n = g.Count;
            return new PlaceGroup { Id = i, Lat = g.Sum(r => r.Lat ?? 0) / n, Lon = g.Sum(r => r.Lon ?? 0) / n, Rows = g };
        }).ToList();
        const string b = "FROM resolution r WHERE ";
        Missing = (c.ScalarInt($"SELECT COUNT(*) {b}{Manual.Filter.Either.Sql()};"),
                   c.ScalarInt($"SELECT COUNT(*) {b}{Manual.Filter.Date.Sql()};"),
                   c.ScalarInt($"SELECT COUNT(*) {b}{Manual.Filter.Place.Sql()};"));
        var rp = new List<(double, double, int)>();
        using (var st = c.TryPrepare("""
            SELECT lat, lon, COUNT(*) FROM manual_fact WHERE lat IS NOT NULL
            GROUP BY round(lat, 5), round(lon, 5) ORDER BY MAX(set_at) DESC LIMIT 6;
            """))
            while (st != null && st.Step()) rp.Add((st.Double(0), st.Double(1), st.Int(2)));
        RecentPlaces = rp;
        Touch();
    }

    public void SetFillFilter(Manual.Filter f) { FillFilter = f; LoadFill(); }

    /// Enter a day and/or a place for many photographs at once.
    public void Fill(IReadOnlyList<int> clusters, DateTime? day, (double Lat, double Lon)? place)
    {
        if (catalog is not { } c || Progress.Running || clusters.Count == 0 || (day == null && place == null)) return;
        SnapshotForUndo(L($"Fill in {clusters.Count} photo{(clusters.Count == 1 ? "" : "s")}"));
        string? dayString = day is { } d ? Fmt.F($"{d.Year:0000}:{d.Month:00}:{d.Day:00}") : null;
        Manual.Set(c, clusters: clusters, day: dayString, lat: place?.Lat, lon: place?.Lon);
        Notice = L($"Filled in {clusters.Count} photograph{(clusters.Count == 1 ? "" : "s")}")
            + (dayString != null ? " — " + PrettyDay(dayString + " 12:00:00") : "")
            + (place is { } p ? " at " + PlaceLabel(p.Lat, p.Lon) : "")
            + L(". Nothing on disk has changed.");
        Reresolve();
    }

    /// Accept the places worked out for these photographs, as they stand now.
    public void ConfirmPlaces(IReadOnlyList<Manual.Row> rows)
    {
        if (catalog is not { } c || Progress.Running || rows.Count == 0) return;
        SnapshotForUndo(L($"Accept {rows.Count} worked-out place{(rows.Count == 1 ? "" : "s")}"));
        Manual.Confirm(c, places: rows.Where(r => r.Lat != null && r.Lon != null).Select(r => (r.Id, r.Lat!.Value, r.Lon!.Value)).ToList());
        Notice = L($"Accepted the place worked out for {rows.Count} photograph{(rows.Count == 1 ? "" : "s")}. Nothing on disk has changed; Ctrl+Z takes it back.");
        Reresolve();
    }

    public void ClearFill(IReadOnlyList<int> clusters, bool day, bool place)
    {
        if (catalog is not { } c || Progress.Running || clusters.Count == 0) return;
        SnapshotForUndo(L("Clear what was filled in"));
        Manual.Set(c, clusters: clusters, clearDay: day, clearPlace: place);
        Reresolve();
    }

    // MARK: place rules

    public List<Resolver.PlaceRule> PlaceRules = new();
    public void LoadRules() { if (catalog is { } c) PlaceRules = Pipeline.Rules(c); }

    /// Use one located photograph's place for the unlocated ones in its folder, or
    /// between two days.
    public void AddRule(Decisions.Asset asset, string? folder, int? d0, int? d1)
    {
        if (catalog is not { } c || asset.Resolution is not { } r || r.Lat is not { } la || r.Lon is not { } lo) return;
        SnapshotForUndo(L("Add a place rule"));
        string? when = null;
        if (d0 is { } a)
        {
            var b = d1 ?? a;
            when = a == b ? Resolver.DayLabel(a) : $"{Resolver.DayLabel(a)} – {Resolver.DayLabel(b)}";
        }
        var label = string.Join(", ", new[] { folder != null ? $"“{folder}”" : null, when }.Where(x => x != null))
            + L($" — where {asset.Canonical?.Name ?? "a photograph"} was taken");
        Pipeline.AddRule(c, folder: folder, from: d0, to: d1, lat: la, lon: lo, label: label);
        LoadRules(); Reresolve();
    }

    public void DeleteRule(int id)
    {
        if (catalog is not { } c) return;
        SnapshotForUndo(L("Remove a place rule"));
        Pipeline.DeleteRule(c, id); LoadRules(); Reresolve();
    }

    // MARK: timeline

    public sealed record MonthRow(string Month, int Read, int Worked, int Unknown)   // Month: "2019-07"
    {
        public string Id => Month;
        public int Total => Read + Worked + Unknown;
        public int Year => Fmt.ParseInt(Month.Length >= 4 ? Month[..4] : "") ?? 0;
        public int MonthNumber => Fmt.ParseInt(Month.Length >= 7 ? Month[5..7] : "") ?? 1;
    }
    public List<MonthRow> Months = new();

    public void LoadTimeline()
    {
        if (catalog is not { } c) return;
        var @out = new List<MonthRow>();
        const string worked = """
            (time_source LIKE 'mtime%' OR time_source LIKE '%date only%'
             OR zone_source IN ('from a nearby photo''s own offset','nearest dated photo','nearest photo in time'))
            """;
        using (var st = c.TryPrepare($"""
            SELECT substr(replace(local_time, ':', '-'), 1, 7) AS m,
                   SUM(utc_offset IS NOT NULL AND NOT {worked}),
                   SUM(utc_offset IS NOT NULL AND {worked}),
                   SUM(utc_offset IS NULL)
            FROM resolution WHERE local_time IS NOT NULL AND local_time >= '1990'
            GROUP BY m ORDER BY m;
            """))
            while (st != null && st.Step()) @out.Add(new MonthRow(st.Text(0) ?? "", st.Int(1), st.Int(2), st.Int(3)));
        Months = @out;
    }

    // MARK: checks — contradictions in the result (Audit)

    public sealed record AuditRow(Audit.Finding Finding, string Path, string Before, string After)   // local clock now, and once corrected
    {
        public string Id => Finding.Id;
    }
    public List<AuditRow> Audit = new();
    public int Corrected;

    /// Counts loads of the cards. While one is under way the cards on screen name the
    /// groups of the grouping before, and a press would correct whichever photographs
    /// now carry those numbers (audit R18): `Correct` waits, and a slow load that is
    /// overtaken by a newer one does not put its cards back.
    private int auditLoad = 0, auditLoaded = 0;

    public void LoadAudit()
    {
        if (catalog is not { } c) return;
        LoadTimeline();
        auditLoad += 1;
        var token = auditLoad;
        Task.Run(() =>
        {
            var res = Resolver.Resolve(Pipeline.Claims(c), picks: Pipeline.Picks(c),
                                       @params: Pipeline.Params(c), fixes: Pipeline.Fixes(c), rules: Pipeline.Rules(c), manual: Manual.Load(c)).Out;
            var byID = new Dictionary<int, Resolver.Resolved>();
            foreach (var r in res) byID[r.ClusterID] = r;
            var paths = new Dictionary<int, string>();
            using (var st = c.TryPrepare("SELECT m.cluster_id, f.path FROM member m JOIN file f ON f.id=m.file_id WHERE m.role='canonical';"))
                while (st != null && st.Step()) paths[st.Int(0)] = st.Text(1) ?? "";
            var rows = new List<AuditRow>();
            foreach (var f in PhotoMerge.Audit.Zones(res))
            {
                if (!byID.TryGetValue(f.ClusterID, out var r) || r.LocalTime is not { } t || r.Instant is not { } i) continue;
                rows.Add(new AuditRow(f, paths.GetValueOrDefault(f.ClusterID, ""), t,
                                      Resolver.WallClock(i, offset: Resolver.OffsetSeconds(f.Expected))));
            }
            var n = res.Count(r => r.ZoneSource == "you corrected it");
            Main(() =>
            {
                if (token != auditLoad) return;
                Audit = rows; Corrected = n; auditLoaded = token;
            });
        });
    }

    /// Correct these photographs to the offset their surroundings record: the moment
    /// stands and the clock moves — or, with `keepClock`, the clock stands and the
    /// moment moves, for a camera that showed local time under a wrongly stamped zone.
    public void Correct(IReadOnlyList<AuditRow> rows, bool keepClock = false)
    {
        if (catalog is not { } c || Progress.Running || auditLoaded != auditLoad) return;
        SnapshotForUndo(rows.Count == 1 ? L("Correct a time zone") : L($"Correct {rows.Count} time zones"));
        Pipeline.Fix(c, rows.Select(r => (r.Finding.ClusterID, (string?)r.Finding.Expected)).ToList(), keepClock: keepClock);
        Reresolve();
    }

    public void UndoCorrections()
    {
        if (catalog is not { } c || Progress.Running) return;
        SnapshotForUndo(L("Remove corrections"));
        c.TryTransaction(() => c.Run("DELETE FROM zone_fix;"));
        Reresolve();
    }

    // MARK: export

    /// A one-line result shown in the status bar until the next run.
    public string? Notice;

    /// Write the findings to `path` — JSON if it ends in .json, else CSV.
    public void ExportFindings(string path)
    {
        if (catalog is not { } c || Stats.Assets == 0) return;
        var asJSON = Paths.Ext(path).ToLowerInvariant() == "json";
        Task.Run(() =>
        {
            var recs = Export.Records(c);
            string result;
            try
            {
                var data = asJSON ? Export.Json(recs) : new System.Text.UTF8Encoding(false).GetBytes(Export.Csv(recs));
                var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
                File.WriteAllBytes(tmp, data);
                File.Move(tmp, path, true);
                result = L($"Exported {recs.Count} photographs to {Paths.FileName(path)}.");
            }
            catch (Exception e) { result = L($"Export failed: {e.Message}"); }
            Main(() => Notice = result);
        });
    }

    // MARK: the save, file by file (UX G5, G6)

    /// Every file a save would write and every extra copy it leaves out — or, with
    /// `done`, what the save into the current library did.
    public async Task<List<PlanList.Row>> PlanRows(bool done)
    {
        if (catalog is not { } c) return new();
        var root = OutputRoot;
        return await Task.Run(() =>
        {
            if (done && root is { } r) return PlanList.Done(c, root: r);
            return PlanList.Preview(c);
        });
    }

    /// The list as a CSV, written only where the person chooses (`path`, from the
    /// save dialog the window shows; its title and file name are the view's).
    public void SaveList(IReadOnlyList<PlanList.Row> rows, string path)
    {
        try
        {
            var data = new System.Text.UTF8Encoding(false).GetBytes(PlanList.Csv(rows));
            var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, true);
            Notice = L($"Saved the list of {rows.Count} files to {Paths.FileName(path)}.");
        }
        catch (Exception e)
        {
            Notice = L($"Could not save the list: {e.Message}");
        }
        Touch();
    }

    // MARK: reads for the UI

    public sealed class Group
    {
        public int Id { get; init; }
        public string Method { get; init; } = "";
        public int Size { get; init; }
        public long Wasted { get; init; }
        public string? LocalTime { get; init; }
        public string? TimeSource { get; init; }
        public string? UtcOffset { get; init; }
        public string? ZoneSource { get; init; }
        public double? Lat { get; init; }
        public double? Lon { get; init; }
        public string? PlaceSource { get; init; }
        public List<FileRow> Files { get; set; } = new();

        /// What a row shows: a change in any of it rebuilds the row.
        public string Signature =>
            $"{Id}|{Method}|{Size}|{Wasted}|{LocalTime}|{TimeSource}|{UtcOffset}|{ZoneSource}|{Lat}|{Lon}|{PlaceSource}|"
            + string.Join(";", Files.Select(f => $"{f.Id},{f.Role},{f.Reason}"));
    }

    public sealed record FileRow(int Id, string Path, string Role, string? Reason, int W, int H, long Bytes)
    {
        public string? ContentID { get; init; } = null;   // Apple's Live Photo identifier, still and clip alike

        /// The Live Photo's motion clip, or another copy of it: saved with the photo,
        /// never a copy to choose between.
        public bool IsClip => Role == "companion" || Reason == "duplicate: another copy of the motion clip";
    }

    /// The survey for one source: what is in it, and how far reading it has got.
    public sealed record SourceInfo
    {
        public int Id { get; init; }
        public string Path { get; init; } = "";
        public int Files, Images, Videos;
        public long Bytes;
        public int Unread, Unreadable;
        public int Unrecognised;                  // files that are not a photo or video the app reads
        public string UnrecognisedKinds = "";     // "avi ×3, mkv ×1"
        public string? Earliest, Latest;
        public bool Available = true;
        public string Exclude = "";
    }
    public List<SourceInfo> SourceInfos = new();

    public void RefreshSources()
    {
        if (catalog is not { } c) return;
        var @out = new List<SourceInfo>();
        using (var st = c.TryPrepare("""
            SELECT s.id, s.path, COUNT(f.id),
                   COALESCE(SUM(f.kind='image'),0), COALESCE(SUM(f.kind='video'),0),
                   COALESCE(SUM(f.size),0), COALESCE(SUM(f.state='scanned'),0),
                   COALESCE(SUM(f.state='failed'),0),
                   MIN(CASE WHEN f.captured_at >= '1990' THEN f.captured_at END), MAX(f.captured_at),
                   COALESCE(s.exclude, ''), COALESCE(s.unrecognised, 0), COALESCE(s.unrecognised_kinds, '')
            FROM source s LEFT JOIN file f ON f.source_id = s.id
            GROUP BY s.id ORDER BY s.id;
            """))
        {
            while (st != null && st.Step())
            {
                var i = new SourceInfo { Id = st.Int(0), Path = st.Text(1) ?? "" };
                i.Files = st.Int(2); i.Images = st.Int(3); i.Videos = st.Int(4); i.Bytes = st.Long(5);
                i.Unread = st.Int(6); i.Unreadable = st.Int(7);
                i.Earliest = st.Text(8); i.Latest = st.Text(9); i.Exclude = st.Text(10) ?? "";
                i.Unrecognised = st.Int(11); i.UnrecognisedKinds = st.Text(12) ?? "";
                i.Available = Directory.Exists(i.Path);
                @out.Add(i);
            }
        }
        SourceInfos = @out;
        Sources = @out.Select(s => s.Path).ToList();
    }

    /// Save what to leave out of a source. Applied by the next scan, which forgets
    /// anything already read that now matches.
    public void SetExclusions(int id, string text)
    {
        if (catalog is not { } c) return;
        SnapshotForUndo(L("Change exclusions"));
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("UPDATE source SET exclude = ? WHERE id = ?;");
            st.Bind(1, text.Length == 0 ? null : text).Bind(2, id).Done();
        });
        RefreshSources();
        Touch();
    }

    /// Forget one source and everything read from it, then regroup what remains.
    /// The folder itself is not touched.
    public void RemoveSource(int id)
    {
        if (catalog is not { } c || Progress.Running) return;
        c.TryTransaction(() =>
        {
            using var st = c.Prepare("DELETE FROM source WHERE id = ?;");
            st.Bind(1, id).Done();
        });
        RefreshSources();
        Regroup();
    }

    public void RefreshStats()
    {
        if (catalog is not { } c) return;
        var s = new StatsState();
        s.Files = c.ScalarInt("SELECT COUNT(*) FROM file;");
        s.Images = c.ScalarInt("SELECT COUNT(*) FROM file WHERE kind='image';");
        s.Videos = c.ScalarInt("SELECT COUNT(*) FROM file WHERE kind='video';");
        s.Assets = c.ScalarInt("SELECT COUNT(*) FROM cluster;");
        s.Duplicates = c.ScalarInt("SELECT COUNT(*) FROM member WHERE role='duplicate';");
        s.WastedBytes = c.ScalarLong("SELECT COALESCE(SUM(wasted),0) FROM cluster;");
        // from `resolution` — what the resolver decided, not what a file happened to claim
        // A file's modified date is not a capture date: such a photo is filed under
        // Undated, so it must not count as dated either ("100% dated" beside "23
        // without a date" on a real test set).
        s.Dated = c.ScalarInt("SELECT COUNT(*) FROM resolution WHERE local_time IS NOT NULL AND time_source NOT LIKE 'mtime%';");
        s.Zoned = c.ScalarInt("SELECT COUNT(*) FROM resolution WHERE utc_offset IS NOT NULL;");
        s.Located = c.ScalarInt("SELECT COUNT(*) FROM resolution WHERE lat IS NOT NULL;");
        s.InferredPlace = c.ScalarInt("SELECT COUNT(*) FROM resolution WHERE place_source NOT IN ('measured','sidecar GPS','none');");
        s.GuessedTime = c.ScalarInt("SELECT COUNT(*) FROM resolution WHERE time_source LIKE 'mtime%';");
        Stats = s;
    }

    /// How each place was arrived at, for the Dates & places pane.
    public List<(string Source, int Count)> PlaceBreakdown = new();

    public void RefreshBreakdown()
    {
        if (catalog is not { } c) return;
        var rows = new List<(string, int)>();
        using (var st = c.TryPrepare("""
            SELECT COALESCE(place_source,'none') AS s, COUNT(*) FROM resolution
            GROUP BY s ORDER BY COUNT(*) DESC;
            """))
            while (st != null && st.Step()) rows.Add((st.Text(0) ?? "none", st.Int(1)));
        PlaceBreakdown = rows;
    }

    public int GroupsTotal;     // all groups with a duplicate; `Groups` shows the first `limit`

    public void LoadGroups(int limit = 300)
    {
        if (catalog is not { } c) return;
        GroupsTotal = c.ScalarInt("SELECT COUNT(*) FROM cluster c WHERE EXISTS (SELECT 1 FROM member d WHERE d.cluster_id = c.id AND d.role = 'duplicate');");
        var @out = new List<Group>();
        using (var st = c.TryPrepare($"""
            SELECT c.id, c.method, (SELECT COUNT(*) FROM member x WHERE x.cluster_id = c.id AND x.role IN ('canonical','duplicate')), c.wasted,
                   r.local_time, r.time_source, r.utc_offset, r.zone_source,
                   r.lat, r.lon, r.place_source
            FROM cluster c LEFT JOIN resolution r ON r.cluster_id = c.id
            WHERE EXISTS (SELECT 1 FROM member d WHERE d.cluster_id = c.id AND d.role = 'duplicate')
            ORDER BY c.wasted DESC LIMIT {limit};
            """))
        {
            while (st != null && st.Step())
            {
                @out.Add(new Group
                {
                    Id = st.Int(0), Method = st.Text(1) ?? "", Size = st.Int(2), Wasted = st.Long(3),
                    LocalTime = st.Text(4), TimeSource = st.Text(5), UtcOffset = st.Text(6), ZoneSource = st.Text(7),
                    Lat = st.DoubleOrNull(8), Lon = st.DoubleOrNull(9), PlaceSource = st.Text(10),
                });
            }
        }
        using (var st = c.TryPrepare("""
            SELECT f.id, f.path, m.role, m.reason, f.width, f.height, f.size, f.content_id
            FROM member m JOIN file f ON f.id = m.file_id
            WHERE m.cluster_id = ?
            ORDER BY CASE m.role WHEN 'canonical' THEN 0 ELSE 1 END, f.size DESC;
            """))
        {
            foreach (var g in @out)
            {
                if (st == null) break;
                st.Bind(1, g.Id);
                var files = new List<FileRow>();
                while (st.Step())
                    files.Add(new FileRow(st.Int(0), st.Text(1) ?? "", st.Text(2) ?? "", st.Text(3), st.Int(4), st.Int(5), st.Long(6))
                    {
                        ContentID = st.Text(7),
                    });
                st.Reset();
                g.Files = files;
            }
        }
        Groups = @out;
    }

    /// True if the frame decoder for videos (ffmpeg) is there; without it videos are
    /// matched only when their files are identical.
    public static bool HasVideoDecoder => VideoExtractor.Ffmpeg != null;
}
