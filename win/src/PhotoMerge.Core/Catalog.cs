using SQLitePCL;

namespace PhotoMerge;

public sealed class CatalogException : Exception
{
    public CatalogException(string message) : base(message) { }
}

/// The catalog is the product (PLAN §6). Every fingerprint and every decision is
/// persisted; the UI is a view over this, never over in-memory state.
public sealed class Catalog : IDisposable
{
    private sqlite3? db;
    private readonly object queue = new();
    public string Url { get; }

    static Catalog() { Batteries_V2.Init(); }

    public Catalog(string url)
    {
        Url = url;
        var dir = Path.GetDirectoryName(url);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var rc = raw.sqlite3_open_v2(url, out db,
            raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE | raw.SQLITE_OPEN_FULLMUTEX, null);
        if (rc != raw.SQLITE_OK)
            throw new CatalogException("open: " + (db != null ? raw.sqlite3_errmsg(db).utf8_to_string() : "error " + rc));
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        Exec("PRAGMA foreign_keys=ON;");
        Exec("PRAGMA busy_timeout=5000;");
        Migrate();
    }

    public void Dispose()
    {
        if (db != null) { raw.sqlite3_close_v2(db); db = null; }
    }

    // MARK: schema

    private void Migrate()
    {
        Run("""
        CREATE TABLE IF NOT EXISTS source(
            id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE,
            added_at REAL NOT NULL, priority INTEGER NOT NULL DEFAULT 0, exclude TEXT);

        CREATE TABLE IF NOT EXISTS file(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            source_id INTEGER NOT NULL REFERENCES source(id) ON DELETE CASCADE,
            path TEXT NOT NULL UNIQUE, rel_path TEXT NOT NULL,
            size INTEGER NOT NULL, mtime REAL NOT NULL,
            kind TEXT, mime TEXT, ext TEXT,
            sha256 TEXT, pixel_hash TEXT, dhash64 INTEGER, thumb BLOB,
            duration REAL, frames BLOB, ev REAL,
            utc_instant REAL, utc_source TEXT, sidecar TEXT, sidecar_rule TEXT, sc_lat REAL, sc_lon REAL, name_local TEXT, name_utc REAL, name_rule TEXT, album TEXT, folder_year INTEGER, title TEXT, content_id TEXT, motion TEXT,
            width INTEGER, height INTEGER,
            captured_at TEXT, utc_offset TEXT, lat REAL, lon REAL,
            make TEXT, model TEXT,
            state TEXT NOT NULL DEFAULT 'scanned');

        CREATE INDEX IF NOT EXISTS file_sha   ON file(sha256);
        CREATE INDEX IF NOT EXISTS file_pixel ON file(pixel_hash);
        CREATE INDEX IF NOT EXISTS file_state ON file(state);

        CREATE TABLE IF NOT EXISTS cluster(
            id INTEGER PRIMARY KEY, method TEXT NOT NULL, size INTEGER NOT NULL DEFAULT 0,
            wasted INTEGER NOT NULL DEFAULT 0);

        CREATE TABLE IF NOT EXISTS member(
            cluster_id INTEGER NOT NULL REFERENCES cluster(id) ON DELETE CASCADE,
            file_id INTEGER NOT NULL REFERENCES file(id) ON DELETE CASCADE,
            role TEXT NOT NULL, reason TEXT,
            PRIMARY KEY(cluster_id, file_id));

        CREATE INDEX IF NOT EXISTS member_file ON member(file_id);

        CREATE TABLE IF NOT EXISTS resolution(
            cluster_id INTEGER PRIMARY KEY REFERENCES cluster(id) ON DELETE CASCADE,
            local_time TEXT, time_source TEXT,
            utc_offset TEXT, zone_source TEXT,
            lat REAL, lon REAL, place_source TEXT,
            instant REAL);

        -- A timezone a person chose from a ballot. Keyed by day, because a zone is
        -- a property of a day, not of a photograph. Survives re-analysis: the files
        -- may be rescanned and recluster into different ids, but the day stands.
        CREATE TABLE IF NOT EXISTS zone_pick(
            day INTEGER PRIMARY KEY, utc_offset TEXT NOT NULL, chosen_at REAL NOT NULL);

        -- The dials. Stored here, not in preferences, because the stored groups and
        -- resolutions were produced by these values: they travel together.
        CREATE TABLE IF NOT EXISTS setting(key TEXT PRIMARY KEY, value TEXT NOT NULL);

        -- The copy a person chose to keep, by content hash: whichever group it
        -- lands in after a regroup or rescan, it is the one kept.
        CREATE TABLE IF NOT EXISTS keeper(sha TEXT PRIMARY KEY, chosen_at REAL NOT NULL);

        -- Duplicates moved to the Recycle Bin by Tidy, and where each went, to put back.
        CREATE TABLE IF NOT EXISTS trashed(file_id INTEGER PRIMARY KEY, sha TEXT, original TEXT NOT NULL, trash_path TEXT NOT NULL, at REAL NOT NULL);

        -- Look-alikes a move set aside beside the library, and where each came from,
        -- so Undo can put them back. Written before the file moves.
        CREATE TABLE IF NOT EXISTS parked(path TEXT PRIMARY KEY, original TEXT NOT NULL, root TEXT NOT NULL, sha TEXT, partner TEXT, partner_sha TEXT, at REAL NOT NULL);

        -- A day and/or place a person typed in for a photograph that had none.
        CREATE TABLE IF NOT EXISTS manual_fact(sha TEXT PRIMARY KEY, day TEXT, lat REAL, lon REAL, set_at REAL NOT NULL);

        -- "Everything in this folder / between these days was taken here": a place
        -- a person gave, used only where no evidence places a photograph.
        CREATE TABLE IF NOT EXISTS place_rule(
            id INTEGER PRIMARY KEY, folder TEXT, day_from INTEGER, day_to INTEGER,
            lat REAL NOT NULL, lon REAL NOT NULL, label TEXT NOT NULL, created REAL NOT NULL);

        -- A timezone a person corrected on one photograph, keeping its instant:
        -- the file's own offset was contradicted by where and when it was taken.
        CREATE TABLE IF NOT EXISTS zone_fix(sha TEXT PRIMARY KEY, utc_offset TEXT NOT NULL, chosen_at REAL NOT NULL);

        -- The manifest of a written copy: one row per file written, stamped
        -- verified_at only after the written file was read back and matched.
        CREATE TABLE IF NOT EXISTS output(
            file_id INTEGER PRIMARY KEY, cluster_id INTEGER NOT NULL, role TEXT NOT NULL,
            source TEXT NOT NULL, target TEXT NOT NULL, root TEXT NOT NULL,
            state TEXT NOT NULL, written_sha TEXT, error TEXT, verified_at REAL);

        -- Every tier C candidate from the last grouping, and what became of it.
        CREATE TABLE IF NOT EXISTS pair(
            a INTEGER NOT NULL, b INTEGER NOT NULL, distance INTEGER NOT NULL,
            outcome TEXT NOT NULL, mae_hi REAL, mae_lo REAL, PRIMARY KEY(a, b));

        -- A person's verdict on a pair. Keyed by content hash, not file id: ids
        -- change when a folder is rescanned, and the decision must outlive that.
        CREATE TABLE IF NOT EXISTS pair_decision(
            sha_a TEXT NOT NULL, sha_b TEXT NOT NULL, same INTEGER NOT NULL,
            decided_at REAL NOT NULL, PRIMARY KEY(sha_a, sha_b));
        """);
        // Additive migrations: an older catalog must keep working, so every column
        // added after v1 is applied here and failures are ignored when it already
        // exists. Never rewrite or drop — the catalog is the product.
        foreach (var sql in new[]
        {
            "ALTER TABLE file ADD COLUMN intact INTEGER;",
            "ALTER TABLE manual_fact ADD COLUMN confirmed INTEGER NOT NULL DEFAULT 0;",
            "ALTER TABLE source ADD COLUMN unrecognised INTEGER NOT NULL DEFAULT 0;",
            "ALTER TABLE source ADD COLUMN unrecognised_kinds TEXT;",
            "ALTER TABLE zone_fix ADD COLUMN keep_clock INTEGER NOT NULL DEFAULT 0;",
            "ALTER TABLE output ADD COLUMN source_sha TEXT;",
            "CREATE INDEX IF NOT EXISTS file_content ON file(content_id);",
        })
        {
            try { Run(sql); } catch (CatalogException) { }
        }
    }

    // MARK: primitives

    private sqlite3 Db => db ?? throw new CatalogException("the catalog is closed");

    private bool Exec(string sql) => raw.sqlite3_exec(Db, sql) == raw.SQLITE_OK;

    public void Run(string sql)
    {
        if (raw.sqlite3_exec(Db, sql, null, null, out var err) != raw.SQLITE_OK)
            throw new CatalogException(err ?? "unknown");
    }

    /// Serialised writes — SQLite WAL allows one writer.
    public T Write<T>(Func<T> body) { lock (queue) { return body(); } }
    public void Write(Action body) { lock (queue) { body(); } }

    /// Runs `body` inside BEGIN IMMEDIATE … COMMIT; rolls back and rethrows if it throws.
    public void Transaction(Action body)
    {
        lock (queue)
        {
            Run("BEGIN IMMEDIATE;");
            try { body(); Run("COMMIT;"); }
            catch { try { Run("ROLLBACK;"); } catch { } throw; }
        }
    }

    /// Swift's `try? c.transaction { … }`: a failure is swallowed; returns whether it committed.
    public bool TryTransaction(Action body)
    {
        try { Transaction(body); return true; } catch { return false; }
    }

    public Statement Prepare(string sql)
    {
        if (raw.sqlite3_prepare_v2(Db, sql, out var s) != raw.SQLITE_OK || s == null)
            throw new CatalogException(raw.sqlite3_errmsg(Db).utf8_to_string());
        return new Statement(s);
    }

    /// Swift's `try? c.prepare(…)`: null if the statement does not compile.
    public Statement? TryPrepare(string sql)
    {
        try { return Prepare(sql); } catch { return null; }
    }

    public string? Setting(string key)
    {
        using var st = TryPrepare("SELECT value FROM setting WHERE key = ?;");
        if (st == null) return null;
        st.Bind(1, key);
        return st.Step() ? st.Text(0) : null;
    }

    public void SetSetting(string key, string value)
    {
        TryTransaction(() =>
        {
            using var st = Prepare("INSERT OR REPLACE INTO setting(key, value) VALUES(?,?);");
            st.Bind(1, key).Bind(2, value).Done();
        });
    }

    public int LastInsertRowID => (int)raw.sqlite3_last_insert_rowid(Db);

    public string? ScalarText(string sql)
    {
        using var st = TryPrepare(sql);
        if (st == null) return null;
        return st.Step() ? st.Text(0) : null;
    }

    public int ScalarInt(string sql)
    {
        using var st = TryPrepare(sql);
        if (st == null) return 0;
        return st.Step() ? st.Int(0) : 0;
    }

    public long ScalarLong(string sql)
    {
        using var st = TryPrepare(sql);
        if (st == null) return 0;
        return st.Step() ? st.Long(0) : 0;
    }
}

/// Everything a person has decided, as it stood at one moment — for undo.
///
/// The decision tables are small (a row per choice, not per photograph), so a
/// snapshot is cheap, and one mechanism makes every choice in the app undoable:
/// take a snapshot, act; undo restores it. Derived tables — groups, resolutions —
/// are never snapshotted: they are rebuilt from the decisions.
public sealed class Snapshot
{
    public static readonly string[] Tables = { "zone_pick", "pair_decision", "keeper", "zone_fix", "manual_fact", "place_rule", "setting" };
    private readonly Dictionary<string, List<string>> rows = new();   // table -> INSERT statements
    private readonly List<string> excludes = new();                    // UPDATE statements for source.exclude

    /// Settings that describe where a copy was written, not a choice about the photos:
    /// undoing a choice made earlier must not point the manifest at another folder
    /// (review finding 12).
    public static readonly string[] UntouchedSettings = { "output_root", "act_options" };

    private static string Untouched => string.Join(",", UntouchedSettings.Select(s => $"'{s}'"));

    /// Throws rather than returning a partial snapshot: applying one would empty a
    /// table it failed to read (review finding 30).
    public static Snapshot Take(Catalog c)
    {
        var snap = new Snapshot();
        foreach (var t in Tables)
        {
            var cols = new List<string>();
            using (var info = c.Prepare($"PRAGMA table_info({t});"))
                while (info.Step()) { var n = info.Text(1); if (n != null) cols.Add(n); }
            if (cols.Count == 0) continue;
            var values = string.Join(" || ',' || ", cols.Select(x => $"quote({x})"));
            var filter = t == "setting" ? $" WHERE key NOT IN ({Untouched})" : "";
            var ins = new List<string>();
            using (var st = c.Prepare($"SELECT 'INSERT INTO {t}({string.Join(",", cols)}) VALUES(' || {values} || ');' FROM {t}{filter};"))
                while (st.Step()) { var q = st.Text(0); if (q != null) ins.Add(q); }
            snap.rows[t] = ins;
        }
        using (var ex = c.Prepare("SELECT 'UPDATE source SET exclude = ' || quote(exclude) || ' WHERE id = ' || id || ';' FROM source;"))
            while (ex.Step()) { var q = ex.Text(0); if (q != null) snap.excludes.Add(q); }
        return snap;
    }

    public void Apply(Catalog c)
    {
        c.TryTransaction(() =>
        {
            foreach (var (t, ins) in rows)
            {
                if (t == "setting") c.Run($"DELETE FROM setting WHERE key NOT IN ({Untouched});");
                else c.Run($"DELETE FROM {t};");
                foreach (var q in ins) c.Run(q);
            }
            foreach (var q in excludes) c.Run(q);
        });
    }
}

/// Thin wrapper so call sites read like SQL, not like C. Column and parameter
/// indices follow SQLite: parameters from 1, columns from 0.
public sealed class Statement : IDisposable
{
    private sqlite3_stmt? s;
    internal Statement(sqlite3_stmt s) { this.s = s; }

    /// Swift's `finalize()`. Safe to call twice; `using var st = …` calls it too.
    public void Close() { if (s != null) { raw.sqlite3_finalize(s); s = null; } }
    public void Dispose() => Close();

    private sqlite3_stmt S => s ?? throw new CatalogException("statement used after Close()");

    public Statement Bind(int i, string? v)
    {
        if (v != null) raw.sqlite3_bind_text(S, i, v); else raw.sqlite3_bind_null(S, i);
        return this;
    }
    public Statement Bind(int i, int? v)
    {
        if (v != null) raw.sqlite3_bind_int64(S, i, v.Value); else raw.sqlite3_bind_null(S, i);
        return this;
    }
    public Statement Bind(int i, long? v)
    {
        if (v != null) raw.sqlite3_bind_int64(S, i, v.Value); else raw.sqlite3_bind_null(S, i);
        return this;
    }
    public Statement Bind(int i, double? v)
    {
        if (v != null) raw.sqlite3_bind_double(S, i, v.Value); else raw.sqlite3_bind_null(S, i);
        return this;
    }
    public Statement Bind(int i, byte[]? v)
    {
        if (v != null && v.Length > 0) raw.sqlite3_bind_blob(S, i, v); else raw.sqlite3_bind_null(S, i);
        return this;
    }
    public Statement Bind(int i, ulong? v)
    {
        if (v != null) raw.sqlite3_bind_int64(S, i, unchecked((long)v.Value)); else raw.sqlite3_bind_null(S, i);
        return this;
    }
    public Statement Bind(int i, bool v) => Bind(i, v ? 1 : 0);
    public Statement BindNull(int i) { raw.sqlite3_bind_null(S, i); return this; }

    public bool Step() => raw.sqlite3_step(S) == raw.SQLITE_ROW;
    public bool Done() => raw.sqlite3_step(S) == raw.SQLITE_DONE;
    public void Reset() { raw.sqlite3_reset(S); raw.sqlite3_clear_bindings(S); }

    public int Int(int i) => (int)raw.sqlite3_column_int64(S, i);
    public long Long(int i) => raw.sqlite3_column_int64(S, i);
    public ulong UInt64(int i) => unchecked((ulong)raw.sqlite3_column_int64(S, i));
    public double Double(int i) => raw.sqlite3_column_double(S, i);
    public bool IsNull(int i) => raw.sqlite3_column_type(S, i) == raw.SQLITE_NULL;
    public string? Text(int i) => IsNull(i) ? null : raw.sqlite3_column_text(S, i).utf8_to_string();
    public byte[]? Blob(int i) => IsNull(i) ? null : raw.sqlite3_column_blob(S, i).ToArray();

    // Nullable readers, for the common `st.isNull(i) ? nil : st.double(i)`.
    public int? IntOrNull(int i) => IsNull(i) ? null : Int(i);
    public long? LongOrNull(int i) => IsNull(i) ? null : Long(i);
    public double? DoubleOrNull(int i) => IsNull(i) ? null : Double(i);
    public ulong? UInt64OrNull(int i) => IsNull(i) ? null : UInt64(i);
}
