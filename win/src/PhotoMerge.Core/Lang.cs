using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoMerge;

/// The language PhotoMerge speaks: English, or Simplified Chinese.
///
/// Every sentence shown to a person is written in English in the source and wrapped
/// in `L(...)`. The English *is* the key: in English nothing is looked up and nothing
/// changes. In Chinese the key — the English with each interpolation replaced by
/// `{0}`, `{1}`, … in order — is looked up in `zh-Hans.json`, and the values are put
/// back where the Chinese places them. A Chinese sentence may leave a placeholder
/// out: English plural endings ($"photo{(n == 1 ? "" : "s")}") are interpolations too,
/// and Chinese has no use for them. A sentence with no translation stays English.
///
/// Values the catalog stores and the code compares — where a date came from, why a
/// copy was kept — stay English on disk and are translated only when shown (`Ldyn`).
///
/// Switching takes effect at once: `L` reads `Chinese` each time it is called, and
/// the window is drawn again (`Views.ContentView` is keyed on it).
///
/// The Windows table (`win/Resources/zh-Hans.json`) is the Mac one with the Windows
/// wording ("the Recycle Bin", "File Explorer", "Ctrl+Z" …) put into its keys; see
/// `win/tools/i18n.py`.
public static class Lang
{
    public enum Choice { System, En, ZhHans }

    public static string RawValue(this Choice c) => c switch { Choice.En => "en", Choice.ZhHans => "zh-Hans", _ => "system" };
    public static Choice? ChoiceFrom(string? s) => s switch { "system" => Choice.System, "en" => Choice.En, "zh-Hans" => Choice.ZhHans, _ => null };

    /// Where the choice is remembered (the Mac app keeps it in its user defaults).
    public static string SettingsFile => Path.Combine(Platform.AppDataDir(), "language.txt");

    /// What the person picked; `.System` follows Windows' display language.
    public static Choice ChoiceValue
    {
        get
        {
            try { return ChoiceFrom(File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : null) ?? Choice.System; }
            catch { return Choice.System; }
        }
    }

    /// True when sentences are to be shown in Chinese. Tests set this directly.
    public static bool Chinese { get; set; } = Initial();

    private static bool Initial()
    {
        var forced = Environment.GetEnvironmentVariable("PM_LANG");
        if (!string.IsNullOrEmpty(forced)) return forced.StartsWith("zh", StringComparison.Ordinal);
        return Shows(ChoiceValue);
    }

    /// Whether a choice shows Chinese.
    public static bool Shows(Choice c) => c switch
    {
        Choice.En => false,
        Choice.ZhHans => true,
        // Simplified is the only Chinese offered: closer to a reader of Traditional
        // than English is
        _ => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.Ordinal),
    };

    private static (Dictionary<string, string> Strings, Dictionary<string, string> Dynamic)? loaded;
    private static (Dictionary<string, string> Strings, Dictionary<string, string> Dynamic) Loaded => loaded ??= Load();

    /// English key → Chinese template, and the stored-value templates for `Ldyn`.
    public static Dictionary<string, string> Table { get => table ??= Loaded.Strings; set => table = value; }
    private static Dictionary<string, string>? table;
    public static List<(Regex Regex, string Zh)> Dynamic { get => dynamic ??= Compile(Loaded.Dynamic); set => dynamic = value; }
    private static List<(Regex Regex, string Zh)>? dynamic;

    public static (Dictionary<string, string> Strings, Dictionary<string, string> Dynamic) Load(string? path = null)
    {
        var candidates = new List<string?>
        {
            path,
            Path.Combine(Platform.BaseDir, "zh-Hans.json"),
            Environment.GetEnvironmentVariable("PM_ZH"),
        };
        foreach (var p in candidates)
        {
            if (string.IsNullOrEmpty(p)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(p));
                var strings = Read(doc.RootElement, "strings");
                if (strings == null) continue;
                return (strings, Read(doc.RootElement, "dynamic") ?? new());
            }
            catch { }
        }
        return (new(), new());

        static Dictionary<string, string>? Read(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var o) || o.ValueKind != JsonValueKind.Object) return null;
            var d = new Dictionary<string, string>();
            foreach (var p in o.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) d[p.Name] = p.Value.GetString()!;
            return d;
        }
    }

    private static readonly Regex Mark = new(@"\{\d+\}", RegexOptions.CultureInvariant);

    /// "kept: {0}×{1}, {2} KB — most pixels in this group" → a regex matching the
    /// stored English, whose captures fill the Chinese template.
    public static List<(Regex Regex, string Zh)> Compile(Dictionary<string, string> d)
    {
        var out_ = new List<(Regex, string)>();
        // longest first: a specific template wins over a general one
        foreach (var k in d.Keys.OrderByDescending(k => k.Length).ThenBy(k => k, StringComparer.Ordinal))
        {
            var pattern = new StringBuilder("^");
            var at = 0;
            foreach (Match m in Mark.Matches(k))
            {
                pattern.Append(Regex.Escape(k[at..m.Index])).Append("(.*?)");
                at = m.Index + m.Length;
            }
            pattern.Append(Regex.Escape(k[at..])).Append('$');
            try { out_.Add((new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant), d[k])); }
            catch { }
        }
        return out_;
    }

    /// Put `args` into a template: `{i}` becomes args[i].
    /// One pass: a value that itself contains "{0}" — a file named so — is put in as
    /// it is, never filled in again (second review, 10).
    public static string Fill(string template, IReadOnlyList<string> args)
    {
        if (!template.Contains('{')) return template;
        var sb = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                var close = template.IndexOf('}', i);
                if (close > i && int.TryParse(template.AsSpan(i + 1, close - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                    && n >= 0 && n < args.Count)
                {
                    sb.Append(args[n]); i = close + 1; continue;
                }
            }
            sb.Append(template[i]); i++;
        }
        return sb.ToString();
    }

    /// Remember a choice and speak it from now on. Returns whether the language
    /// on screen changes.
    public static bool Set(Choice c)
    {
        try
        {
            if (c == Choice.System) { if (File.Exists(SettingsFile)) File.Delete(SettingsFile); }
            else { Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!); File.WriteAllText(SettingsFile, c.RawValue()); }
        }
        catch { }
        var was = Chinese;
        Chinese = Shows(c);
        return Chinese != was;
    }
}

/// A sentence to translate: the literal parts, and the values put between them.
/// `L($"Moved {n} photo{(n == 1 ? "" : "s")}")` builds the key "Moved {0} photo{1}"
/// and the values ["3", "s"] — exactly what the Mac app's `LString` builds.
[InterpolatedStringHandler]
public struct LString
{
    private readonly StringBuilder key;
    private readonly List<string> args;

    public LString(int literalLength, int formattedCount)
    {
        key = new StringBuilder(literalLength + formattedCount * 3);
        args = new List<string>(formattedCount);
    }

    public LString(string literal) : this(literal.Length, 0) { key.Append(literal); }

    public static implicit operator LString(string literal) => new(literal);

    public void AppendLiteral(string s) => key.Append(s);

    public void AppendFormatted<T>(T value) => Add(Show(value, null));
    public void AppendFormatted<T>(T value, string? format) => Add(Show(value, format));
    public void AppendFormatted<T>(T value, int alignment) => Add(Align(Show(value, null), alignment));
    public void AppendFormatted<T>(T value, int alignment, string? format) => Add(Align(Show(value, format), alignment));

    private void Add(string value)
    {
        key.Append('{').Append(args.Count.ToString(CultureInfo.InvariantCulture)).Append('}');
        args.Add(value);
    }

    private static string Show<T>(T value, string? format) =>
        value is IFormattable f ? f.ToString(format, CultureInfo.InvariantCulture) : value?.ToString() ?? "";

    private static string Align(string s, int alignment) => alignment >= 0 ? s.PadLeft(alignment) : s.PadRight(-alignment);

    public readonly string Key => key?.ToString() ?? "";
    public readonly IReadOnlyList<string> Args => args ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// The English, as it was before wrapping.
    public readonly string English => Lang.Fill(Key, Args);
}

/// `L` and `Ldyn`, imported everywhere (`global using static PhotoMerge.Translate`).
public static class Translate
{
    /// The sentence in the language chosen.
    public static string L(LString s) =>
        Lang.Chinese && Lang.Table.TryGetValue(s.Key, out var zh) ? Lang.Fill(zh, s.Args) : s.English;

    /// A value the catalog stores in English — where a date came from, why a copy was
    /// kept — shown in the language chosen. Unknown values are shown as they are.
    public static string Ldyn(string s)
    {
        if (!Lang.Chinese) return s;
        if (Lang.Table.TryGetValue(s, out var zh)) return zh;
        foreach (var (re, z) in Lang.Dynamic)
        {
            var m = re.Match(s);
            if (!m.Success) continue;
            // a captured piece may itself be a known value ("exif · tag")
            var caps = new List<string>();
            for (var g = 1; g < m.Groups.Count; g++)
                caps.Add(Lang.Table.TryGetValue(m.Groups[g].Value, out var t) ? t : m.Groups[g].Value);
            return Lang.Fill(z, caps);
        }
        return s;
    }
}
