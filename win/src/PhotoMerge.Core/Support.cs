using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PhotoMerge;

internal static class ModuleInit
{
    /// Dates, coordinates and offsets are written into files and SQL as text: a
    /// comma for a decimal point on a German or French Windows would corrupt them.
    [ModuleInitializer]
    internal static void Init()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }
}

/// `Date().timeIntervalSince1970`.
public static class Clock
{
    public static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public static int CurrentYear() => DateTime.UtcNow.Year;
    /// Epoch seconds → UTC DateTime.
    public static DateTime Utc(double epoch) => DateTime.UnixEpoch.AddSeconds(epoch);
    public static double Epoch(DateTime utc) => (utc - DateTime.UnixEpoch).TotalSeconds;
}

/// The NSString path helpers the Swift code leans on, with their exact semantics,
/// working on both "/" and the platform's separator.
public static class Paths
{
    public static readonly char Sep = Path.DirectorySeparatorChar;

    private static int LastSep(string p)
    {
        var i = p.LastIndexOf('/');
        if (Sep != '/') i = Math.Max(i, p.LastIndexOf(Sep));
        return i;
    }

    /// `(path as NSString).lastPathComponent`
    public static string FileName(string path)
    {
        var p = path.Length > 1 ? path.TrimEnd('/', Sep) : path;
        var i = LastSep(p);
        return i < 0 ? p : p[(i + 1)..];
    }

    /// `(path as NSString).deletingLastPathComponent`
    public static string Dir(string path)
    {
        var p = path.Length > 1 ? path.TrimEnd('/', Sep) : path;
        var i = LastSep(p);
        if (i < 0) return "";
        if (i == 0) return p[..1];
        // "C:\file" → "C:\"
        if (i == 2 && p.Length > 1 && p[1] == ':') return p[..3];
        return p[..i];
    }

    /// `pathExtension`: without the dot; "" for none and for dot-files.
    public static string Ext(string path)
    {
        var n = FileName(path);
        var i = n.LastIndexOf('.');
        return i <= 0 || i == n.Length - 1 ? "" : n[(i + 1)..];
    }

    /// `deletingPathExtension` — applied to whatever is passed (a name or a path).
    public static string DropExt(string path)
    {
        var e = Ext(path);
        return e.Length == 0 ? path : path[..^(e.Length + 1)];
    }

    /// The file name without its extension.
    public static string Stem(string path) => DropExt(FileName(path));

    /// `appendingPathComponent`, with the platform separator.
    public static string Join(string dir, string name)
    {
        if (dir.Length == 0) return name;
        return dir.EndsWith('/') || dir.EndsWith(Sep) ? dir + name : dir + Sep + name;
    }
    public static string Join(string dir, params string[] names)
    {
        foreach (var n in names) dir = Join(dir, n);
        return dir;
    }

    /// A path as the catalog stores `rel_path`: always "/" between components, so
    /// folder rules and exclusions read the same on every platform.
    public static string Slashed(string path) => Sep == '/' ? path : path.Replace(Sep, '/');

    /// `pathComponents` of a relative, slashed path.
    public static string[] Components(string rel) =>
        Slashed(rel).Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// True if `path` lies inside `root` (not equal to it). Case is ignored on Windows.
    public static bool IsInside(string path, string root)
    {
        var r = root.TrimEnd('/', Sep);
        if (path.Length <= r.Length + 1) return false;
        var c = path[r.Length];
        if (c != '/' && c != Sep) return false;
        return path.StartsWith(r, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// `path` relative to `root`, slashed; null if it is not inside.
    public static string? Relative(string path, string root)
    {
        if (!IsInside(path, root)) return null;
        return Slashed(path[(root.TrimEnd('/', Sep).Length + 1)..]);
    }

    /// The path with symlinks and `..` resolved, as realpath(3); the input if it cannot be.
    public static string Real(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var info = new DirectoryInfo(full);
            var target = info.Exists ? info.ResolveLinkTarget(true) : null;
            return target?.FullName ?? full;
        }
        catch { return path; }
    }
}

/// fnmatch(3) with no flags: `*` and `?` match any character, including "/".
public static class Glob
{
    private static readonly Dictionary<string, Regex> cache = new();

    public static bool Match(string pattern, string text)
    {
        Regex re;
        lock (cache)
        {
            if (!cache.TryGetValue(pattern, out re!))
            {
                var sb = new StringBuilder("^");
                for (var i = 0; i < pattern.Length; i++)
                {
                    var ch = pattern[i];
                    if (ch == '*') sb.Append(".*");
                    else if (ch == '?') sb.Append('.');
                    else if (ch == '[')
                    {
                        var close = pattern.IndexOf(']', i + 2 <= pattern.Length ? i + 2 : i + 1);
                        if (close < 0) { sb.Append("\\["); continue; }
                        var body = pattern[(i + 1)..close];
                        if (body.StartsWith('!')) body = "^" + body[1..];
                        sb.Append('[').Append(body.Replace("\\", "\\\\")).Append(']');
                        i = close;
                    }
                    else if (ch == '\\' && i + 1 < pattern.Length) sb.Append(Regex.Escape(pattern[++i].ToString()));
                    else sb.Append(Regex.Escape(ch.ToString()));
                }
                sb.Append('$');
                try { re = new Regex(sb.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant); }
                catch { re = new Regex("(?!)"); }
                cache[pattern] = re;
            }
        }
        return re.IsMatch(text);
    }
}

/// Small helpers for things Swift has built in.
public static class Fmt
{
    /// `String(format:)` with the invariant culture.
    public static string F(FormattableString s) => FormattableString.Invariant(s);

    public static double? ParseDouble(string? s) =>
        s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static int? ParseInt(string? s) =>
        s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static long? ParseLong(string? s) =>
        s != null && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static string Hex(ReadOnlySpan<byte> d) => Convert.ToHexString(d).ToLowerInvariant();

    /// Swift's `"\(double)"`: the shortest text that round-trips, always with a
    /// decimal point ("3.0", not "3").
    public static string Swift(double v)
    {
        var s = v.ToString("R", CultureInfo.InvariantCulture);
        return s.Contains('.') || s.Contains('E') || s.Contains('N') || s.Contains('∞') ? s : s + ".0";
    }
}
