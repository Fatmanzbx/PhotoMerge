using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PhotoMerge;

/// Swift's `ExifTool.Err`: `.notFound`, `.died`, `.failed(String)`.
public sealed class ExifToolException : Exception
{
    public enum Kind { NotFound, Died, Failed }

    public Kind KindValue { get; }
    /// exiftool's own words, for `Failed`.
    public string Output { get; }

    public ExifToolException(Kind kind, string output = "")
        : base(kind switch
        {
            Kind.NotFound => "notFound",
            Kind.Died => "died",
            _ => "failed(\"" + output + "\")",
        })
    {
        KindValue = kind;
        Output = output;
    }
}

/// A persistent exiftool process. Bundled, not linked: exiftool is Perl under
/// GPL/Artistic, so it ships as a separate executable run as a subprocess (SPIKES §1).
/// `-stay_open` keeps one Perl interpreter alive across thousands of files — the
/// per-invocation start-up is otherwise most of the cost.
///
/// One instance per writer thread; each call is serialised on its own lock.
public sealed class ExifTool : IDisposable
{
    private readonly Process process = new();
    private readonly Stream input;
    private readonly Stream output;
    private readonly object @lock = new();
    private byte[] buffer = new byte[64 * 1024];
    private int filled;
    /// What exiftool wrote to stderr since the current command began. .NET cannot
    /// merge stderr into the stdout pipe as the Mac app does, so it is drained on a
    /// thread of its own and appended to the command's output.
    private readonly MemoryStream errors = new();
    private bool disposed;

    private static readonly byte[] marker = Encoding.UTF8.GetBytes("{ready}");

    /// The bundled copy, else one the developer points at, else one on PATH (Homebrew's).
    public static string? Locate()
    {
        if (Platform.IsWindows)
        {
            var bundled = Path.Combine(Platform.BaseDir, "exiftool", "exiftool.exe");
            if (File.Exists(bundled)) return bundled;
        }
        return Platform.LocateTool("exiftool", "PM_EXIFTOOL");
    }

    /// True if the file is a script (`#!…`) rather than a program.
    private static bool IsScript(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return fs.ReadByte() == '#' && fs.ReadByte() == '!';
        }
        catch { return false; }
    }

    public ExifTool()
    {
        if (Locate() is not {} tool) throw new ExifToolException(ExifToolException.Kind.NotFound);
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
        };
        // Run through the system Perl explicitly: the script's own shebang names a
        // Homebrew perl that a user's machine will not have. On Windows the bundled
        // exiftool.exe carries its own Perl and is run directly.
        if (!Platform.IsWindows && IsScript(tool) && File.Exists("/usr/bin/perl"))
        {
            info.FileName = "/usr/bin/perl";
            info.ArgumentList.Add(tool);
        }
        else info.FileName = tool;
        foreach (var a in new[] { "-stay_open", "True", "-@", "-",
                                  // file names arrive as UTF-8 on every platform: without this a
                                  // non-ASCII Windows path is read in the system code page
                                  "-common_args", "-charset", "filename=utf8" })
            info.ArgumentList.Add(a);
        process.StartInfo = info;
        process.Start();
        input = process.StandardInput.BaseStream;
        output = process.StandardOutput.BaseStream;
        var err = process.StandardError.BaseStream;
        var drain = new Thread(() =>
        {
            var chunk = new byte[4096];
            try
            {
                while (true)
                {
                    var n = err.Read(chunk, 0, chunk.Length);
                    if (n <= 0) break;
                    lock (errors) errors.Write(chunk, 0, n);
                }
            }
            catch { }
        }) { IsBackground = true, Name = "exiftool stderr" };
        drain.Start();
    }

    ~ExifTool() { Shutdown(wait: false); }

    public void Dispose()
    {
        Shutdown(wait: true);
        GC.SuppressFinalize(this);
    }

    private bool IsRunning
    {
        get { try { return !process.HasExited; } catch { return false; } }
    }

    private void Shutdown(bool wait)
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (IsRunning)
            {
                if (wait)
                {
                    try
                    {
                        input.Write(Encoding.UTF8.GetBytes("-stay_open\nFalse\n"));
                        input.Flush();
                        input.Close();
                    }
                    catch { }
                    if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
                }
                else process.Kill(entireProcessTree: true);
            }
        }
        catch { }
        try { process.Dispose(); } catch { }
    }

    /// Run one command; returns exiftool's combined output for it.
    public string Run(IReadOnlyList<string> args) => Run(args, expect: null);

    /// `expect` is the text that means success. exiftool's errors go to stderr, which
    /// arrives on a pipe of its own: when the success text is missing, the error is
    /// given a moment to arrive so that it is part of what is reported.
    private string Run(IReadOnlyList<string> args, string? expect)
    {
        lock (@lock)
        {
            if (disposed || !IsRunning) throw new ExifToolException(ExifToolException.Kind.Died);
            lock (errors) errors.SetLength(0);      // anything still there belongs to an earlier command
            // one argument per line: filenames with spaces need no quoting this way
            var cmd = string.Join("\n", args.Select(a => a.Replace("\n", " "))) + "\n-execute\n";
            try
            {
                input.Write(Encoding.UTF8.GetBytes(cmd));
                input.Flush();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                throw new ExifToolException(ExifToolException.Kind.Died);
            }
            while (true)
            {
                var r = buffer.AsSpan(0, filled).IndexOf(marker);
                if (r >= 0)
                {
                    var text = Encoding.UTF8.GetString(buffer, 0, r);
                    var end = r + marker.Length;
                    while (end < filled && (buffer[end] == 0x0A || buffer[end] == 0x0D)) end++;
                    Buffer.BlockCopy(buffer, end, buffer, 0, filled - end);
                    filled -= end;
                    text = text.Trim();
                    if (expect != null && !text.Contains(expect, StringComparison.Ordinal))
                    {
                        var waited = Stopwatch.StartNew();
                        while (waited.ElapsedMilliseconds < 50)
                        {
                            lock (errors) if (errors.Length > 0) break;
                            Thread.Sleep(2);
                        }
                    }
                    string err;
                    lock (errors) { err = Encoding.UTF8.GetString(errors.GetBuffer(), 0, (int)errors.Length).Trim(); errors.SetLength(0); }
                    if (err.Length == 0) return text;
                    return text.Length == 0 ? err : text + "\n" + err;
                }
                if (filled == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
                int n;
                try { n = output.Read(buffer, filled, buffer.Length - filled); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { n = 0; }
                if (n <= 0) throw new ExifToolException(ExifToolException.Kind.Died);
                filled += n;
            }
        }
    }

    /// Write tags to a file in place. Refuses to report success on exiftool's
    /// "0 image files updated", which is how its silent failures look (BUILDLOG §2.4).
    public void Write(string path, IReadOnlyDictionary<string, string> tags, IReadOnlyList<string>? extra = null)
    {
        if (tags.Count == 0) return;
        // No -q: besides quieting messages it suppresses the `{ready}` marker the
        // stay-open protocol depends on, and the reader then waits forever.
        var args = new List<string> { "-overwrite_original", "-m" };
        if (extra != null) args.AddRange(extra);
        args.AddRange(tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"-{t.Key}={t.Value}"));
        args.Add(path);
        const string success = "1 image files updated";
        var @out = Run(args, expect: success);
        // Success is exiftool saying so, not the absence of an error.
        if (!@out.Contains(success, StringComparison.Ordinal)) throw new ExifToolException(ExifToolException.Kind.Failed, @out);
    }

    /// Read tags back, as `Group:Tag → value`, for verification. JSON output, so
    /// the group and the tag name are never confused with the value.
    public Dictionary<string, string> Read(string path, IReadOnlyList<string> tags)
    {
        var args = new List<string> { "-j", "-G1", "-n" };
        args.AddRange(tags.Select(t => "-" + t));
        args.Add(path);
        var @out = Run(args);
        var r = new Dictionary<string, string>();
        var start = @out.IndexOf('[');
        if (start < 0) return r;
        try
        {
            // one JSON value, and no more: whatever exiftool said on stderr follows it
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(@out[start..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return r;
            foreach (var obj in doc.RootElement.EnumerateArray())
            {
                if (obj.ValueKind != JsonValueKind.Object) return r;
                foreach (var p in obj.EnumerateObject())
                {
                    if (p.Name == "SourceFile") continue;
                    r[p.Name] = Text(p.Value);
                }
                break;      // the first file only
            }
        }
        catch (JsonException) { return new Dictionary<string, string>(); }
        return r;
    }

    /// A JSON value as Swift's `"\(v)"` prints it.
    private static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Number => v.TryGetInt64(out var i) ? i.ToString(CultureInfo.InvariantCulture)
                                                         : v.GetDouble().ToString("R", CultureInfo.InvariantCulture),
        JsonValueKind.True => "1",
        JsonValueKind.False => "0",
        JsonValueKind.Null => "<null>",
        _ => v.GetRawText(),
    };

    public string? Version
    {
        get
        {
            try { var v = Run(new[] { "-ver" }); return v.Length == 0 ? null : v; }
            catch { return null; }
        }
    }
}
