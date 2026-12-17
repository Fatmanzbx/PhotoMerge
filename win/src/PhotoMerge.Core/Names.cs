using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoMerge;

/// Dates hiding in filenames and folder names. Weak evidence, but far better than
/// a file's modification time, which is when it was copied.
///
/// Whether a pattern is a **wall clock** or a **UTC instant** is the whole point:
/// Google Pixel names files in UTC (`PXL_…`), while phones naming `IMG_…` use the
/// local clock. Measured against 4,320 Takeout sidecars that record the true
/// instant: 3,393 of 3,395 Pixel names matched UTC to the second; `IMG_` names sat
/// at −7, −8, +8, −5… hours from it. The Python CLI treated Pixel names as local.
public static class Names
{
    /// Swift: `enum Claim { case wall(String, rule: String); case utc(Double, rule: String) }`.
    /// The unlabelled first value of each case is named `T`.
    public abstract record Claim
    {
        private Claim() { }
        public sealed record Wall(string T, string Rule) : Claim;       // "YYYY:MM:DD HH:MM:SS", no zone
        public sealed record Utc(double T, string Rule) : Claim;        // seconds since epoch
    }

    public const int MinYear = 1995;

    /// Swift's `Names.claim(_:)` — `Claim` is the nested type's name in C#.
    public static Claim? ClaimValue(string filename)
    {
        var name = Paths.DropExt(filename);
        var maxYear = DateTime.Now.Year + 1;

        // PXL_20250720_161254963 — Google Pixel, UTC
        if (Match(name, @"^PXL_(\d{8})_(\d{6})") is { } m1 && Wall(m1[0] + m1[1], maxYear) is { } s1)
            return EpochUTC(s1) is { } e ? new Claim.Utc(e, "Pixel filename (UTC)") : null;
        // IMG_20240101_120000, VID_…, 20240101_120000 — local wall clock
        if (Match(name, @"(?:^|[^0-9])(20\d{6})[_-](\d{6})(?:\d{3})?(?:[^0-9]|$)") is { } m2 && Wall(m2[0] + m2[1], maxYear) is { } s2)
            return new Claim.Wall(s2, "filename");
        // Screenshot_2019-01-01-12-00-00, "Screenshot 2024-01-01 at 12.00.00", and the
        // 12-hour form macOS writes where the clock is set so: "… at 9.08.07 PM", with
        // a plain or a narrow no-break space before the suffix (audit R4).
        if (Match(name, @"((?:19|20)\d{2})-(\d{2})-(\d{2})(?:[ _-]|\s+at\s+)(\d{1,2})[.:-](\d{2})[.:-](\d{2})(?!\d)(?:[\s  ]*([AP])\.?M\b)?") is { } m3
            && (m3.Count > 6 || m3[3].Length == 2))                     // an hour of one digit only with AM or PM
        {
            var hour = Fmt.ParseInt(m3[3]) ?? -1;
            if (m3.Count > 6)
            {
                if (!(hour >= 1 && hour <= 12)) return null;
                hour = hour % 12 + (m3[6].ToUpperInvariant() == "P" ? 12 : 0);
            }
            if (Wall(m3[0] + m3[1] + m3[2] + Fmt.F($"{hour:00}") + m3[4] + m3[5], maxYear) is { } s3)
                return new Claim.Wall(s3, "filename");
        }
        // IMG-20240101-WA0001 — WhatsApp, the date only
        if (Match(name, @"(?:^|[^0-9])(20\d{6})-WA\d+") is { } m4 && Wall(m4[0] + "000000", maxYear) is { } s4)
            return new Claim.Wall(s4, "WhatsApp filename (date only)");
        // mmexport1500000000000, 1500000000000, FB_IMG_1500000000000 — epoch, UTC.
        // Thirteen digits starting with 1 are a millisecond clock and little else.
        if (Match(name, @"(?:^|[^0-9])(1\d{12})(?:[^0-9]|$)") is { } m5 && Fmt.ParseDouble(m5[0]) is { } v5)
        {
            if (EpochClaim(v5 / 1000, maxYear) is { } c) return c;
        }
        // Ten digits are also an order number, a ticket, an id: a date only where the
        // whole name is the number, or an app known to name files so put it there
        // (audit R5 — such a "date" outranked the file's own).
        if (Match(name, @"^(?:wx_camera_|mmexport|fb_img_|screenshot_|video_|photo_|image_|received_)?(1\d{9})(?:\s*\(\d+\)|_\d{1,2}| copy)?$") is { } m6
            && Fmt.ParseDouble(m6[0]) is { } v6)
        {
            if (EpochClaim(v6, maxYear) is { } c) return c;
        }
        return null;
    }

    /// "Photos from 2019" — Takeout's year folders. Anything else that is not a
    /// Takeout wrapper is an album name: a trip, an event, sometimes a place.
    public static (int? Year, string? Album) Folder(string relPath)
    {
        int? year = null; string? album = null;
        var all = Paths.Components(relPath);
        for (var i = 0; i < all.Length - 1; i++)
        {
            var part = all[i];
            if (Match(part, @"^Photos from ((?:19|20)\d{2})$") is { } m) year = Fmt.ParseInt(m[0]);
            else if (!IsStorage(part)) album = part;
        }
        return (year, album);
    }

    /// Folders that organise storage rather than meaning: Takeout's wrappers, a
    /// Photos library's `0`…`F` shards, a camera's `DCIM/100APPLE`, dates.
    public static readonly HashSet<string> StorageNames = new(StringComparer.Ordinal)
    {
        "takeout", "google photos", "dcim", "camera", "pictures", "photos", "originals",
        "masters", "resources", "derivatives", "renders", "screenshots", "downloads",
        "whatsapp images", "whatsapp video", "icloud photos", "export", "exports", "images",
        "videos", "movies", "new folder", "untitled folder", "/", ".",
    };

    public static bool IsStorage(string name)
    {
        var n = TrimSpaces(name.ToLowerInvariant());
        // short Latin names are shards ("F", "0A"); short CJK names are places (東京)
        if ((n.Length <= 2 && n.All(ch => ch < 0x80)) || StorageNames.Contains(n) || n.EndsWith(".photoslibrary", StringComparison.Ordinal)) return true;
        if (Match(n, @"^[0-9a-f-]+$") != null) return true;                 // hex shards, uuids, numbers
        if (Match(n, @"^\d{3}[a-z_]{2,}") != null) return true;             // 100APPLE, 101_PANA
        if (Match(n, @"^(19|20)\d{2}([-_ .]?\d{2}){0,2}$") != null) return true;  // 2019, 2019-07, 2019_07_14
        return false;
    }

    // MARK: helpers

    private static Claim? EpochClaim(double t, int maxYear)
    {
        var y = Clock.Utc(t).ToLocalTime().Year;
        return y >= MinYear && y <= maxYear ? new Claim.Utc(t, "epoch filename (UTC)") : null;
    }

    /// `trimmingCharacters(in: .whitespaces)`: spaces and tabs, not line breaks.
    internal static string TrimSpaces(string s)
    {
        static bool Ws(char ch) => ch == '\t' || char.GetUnicodeCategory(ch) == UnicodeCategory.SpaceSeparator;
        int a = 0, b = s.Length;
        while (a < b && Ws(s[a])) a++;
        while (b > a && Ws(s[b - 1])) b--;
        return s[a..b];
    }

    private static readonly Dictionary<string, Regex> regexes = new();

    private static List<string>? Match(string s, string pattern)
    {
        Regex re;
        lock (regexes)
        {
            if (!regexes.TryGetValue(pattern, out re!))
            {
                re = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                regexes[pattern] = re;
            }
        }
        var m = re.Match(s);
        if (!m.Success) return null;
        var groups = new List<string>();
        for (var i = 1; i < m.Groups.Count; i++) if (m.Groups[i].Success) groups.Add(m.Groups[i].Value);
        return groups;
    }

    /// 14 digits → "YYYY:MM:DD HH:MM:SS", or nil if it is not a real date and time.
    private static string? Wall(string digits, int maxYear)
    {
        var d = new string(digits.Where(char.IsNumber).ToArray());
        if (d.Length < 14) return null;
        int N(int a, int b)
        {
            var part = d[a..b];
            return part.All(char.IsAsciiDigit) ? Fmt.ParseInt(part) ?? -1 : -1;
        }
        var (y, mo, dd, h, mi, s) = (N(0, 4), N(4, 6), N(6, 8), N(8, 10), N(10, 12), N(12, 14));
        if (!(y >= MinYear && y <= maxYear && mo >= 1 && mo <= 12 && dd >= 1 && dd <= 31
              && h >= 0 && h <= 23 && mi >= 0 && mi <= 59 && s >= 0 && s <= 60)) return null;
        return Fmt.F($"{y:0000}:{mo:00}:{dd:00} {h:00}:{mi:00}:{s:00}");
    }

    private static double? EpochUTC(string s) => Resolver.Epoch(s, "+00:00");
}
