using System.Diagnostics;

namespace PhotoMerge;

/// Formatting shared by the UI and by the explanations in `Decisions`. These were
/// free functions in the Swift app; `global using static PhotoMerge.Format` keeps
/// call sites reading the same: `ByteString(n)`, `Pretty(s)`, `PlaceLabel(lat, lon)`.
public static class Format
{
    /// Sizes as Explorer and Finder show them: decimal units.
    public static string ByteString(long n)
    {
        if (n == 0) return "Zero KB";
        var a = Math.Abs((double)n);
        if (a < 1000) return $"{n} bytes";
        if (a < 999_500) return Fmt.F($"{n / 1000.0:0} KB");
        if (a < 999_950_000) return Fmt.F($"{n / 1e6:0.#} MB");
        if (a < 999_995_000_000) return Fmt.F($"{n / 1e9:0.##} GB");
        return Fmt.F($"{n / 1e12:0.##} TB");
    }

    private static readonly string[] months = { "", "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

    /// "2021:03:07 14:22:31" → "7 Mar 2021, 14:22" (in Chinese "2021年3月7日 14:22")
    public static string Pretty(string s)
    {
        var p = Resolver.Parse(s);
        if (p == null) return s;
        if (Lang.Chinese) return Fmt.F($"{p.Value.Y}年{p.Value.Mo}月{p.Value.D}日 {p.Value.H:00}:{p.Value.Mi:00}");
        var mo = p.Value.Mo >= 1 && p.Value.Mo <= 12 ? months[p.Value.Mo] : "?";
        return Fmt.F($"{p.Value.D} {mo} {p.Value.Y}, {p.Value.H:00}:{p.Value.Mi:00}");
    }

    /// Coordinates as a person reads them, not as a database stores them.
    public static string PrettyPlace(double lat, double lon) =>
        Fmt.F($"{Math.Abs(lat):0.0000}°{(lat >= 0 ? "N" : "S")} {Math.Abs(lon):0.0000}°{(lon >= 0 ? "E" : "W")}");

    private static readonly string[] read =
    {
        "exif", "tag", "measured", "sidecar GPS", "Takeout sidecar", "video container",
        "Pixel filename (UTC)", "epoch filename (UTC)", "filename", "you chose it", "you corrected it",
        "you entered it", "you entered the day", "you confirmed it",
    };

    /// Evidence read straight off the file, versus evidence the app worked out.
    public static bool IsInferred(string? source)
    {
        if (string.IsNullOrEmpty(source) || source == "none") return false;
        // "exif · tag", "exif · clock + Takeout sidecar instant", …: read if every part is
        return !source.Split(" · ").All(part =>
            read.Contains(part) || part.StartsWith("clock + ", StringComparison.Ordinal) || part.StartsWith("your rule: ", StringComparison.Ordinal));
    }

    private static readonly bool debug = Environment.GetEnvironmentVariable("PM_DEBUG") != null;

    /// Diagnostics to stderr when launched with PM_DEBUG set. Silent otherwise.
    public static void DebugLog(Func<string> message)
    {
        if (debug) Console.Error.WriteLine(message());
    }
    public static void DebugLog(string message)
    {
        if (debug) Console.Error.WriteLine(message);
    }

    /// The day alone, as `Pretty` writes it.
    public static string PrettyDay(string s)
    {
        var p = Pretty(s);
        if (Lang.Chinese) return p.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return p.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    }

    /// A place as a person says it — "Lisbon, Portugal" — from the offline gazetteer,
    /// falling back to coordinates where no town is near enough to name honestly.
    public static string PlaceLabel(double lat, double lon) =>
        Gazetteer.Describe(lat, lon) ?? PrettyPlace(lat, lon);
}

/// Fault injection for the crash tests: `PM_CRASH=<point>:<n>` kills the process
/// outright the n-th time `point` is reached, as a power cut would. Unset in
/// normal use, when this is one comparison.
public static class Crash
{
    private static readonly (string, int)? spec = Parse();
    private static int hits;

    private static (string, int)? Parse()
    {
        var v = Environment.GetEnvironmentVariable("PM_CRASH");
        if (v == null) return null;
        var i = v.LastIndexOf(':');
        if (i < 0 || !int.TryParse(v[(i + 1)..], out var n)) return null;
        return (v[..i], n);
    }

    public static void Point(string name)
    {
        if (spec == null || spec.Value.Item1 != name) return;
        if (Interlocked.Increment(ref hits) >= spec.Value.Item2) Process.GetCurrentProcess().Kill();
    }
}
