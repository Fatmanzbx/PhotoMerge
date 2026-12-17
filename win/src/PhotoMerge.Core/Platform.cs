using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace PhotoMerge;

/// Everything that differs between Windows (where the app ships) and the Mac or
/// Linux machine it is developed and tested on.
public static class Platform
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    /// Where the catalog lives: %LOCALAPPDATA%\PhotoMerge.
    public static string AppDataDir()
    {
        var over = Environment.GetEnvironmentVariable("PM_HOME");
        if (!string.IsNullOrEmpty(over)) return over;
        var b = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(b)) b = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(b, "PhotoMerge");
    }

    /// The folder the app's own files sit in (places.tsv, exiftool\, ffmpeg\).
    public static string BaseDir => AppContext.BaseDirectory;

    /// A helper program shipped beside the app in a folder of its own name, else
    /// one named by an environment variable, else one on PATH.
    public static string? LocateTool(string name, string envVar)
    {
        var exe = IsWindows ? name + ".exe" : name;
        var candidates = new List<string>
        {
            Path.Combine(BaseDir, name, exe),
            Path.Combine(BaseDir, exe),
        };
        var e = Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrEmpty(e)) candidates.Insert(0, e);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir, exe));
        if (!IsWindows) { candidates.Add("/opt/homebrew/bin/" + name); candidates.Add("/usr/local/bin/" + name); candidates.Add("/usr/bin/" + name); }
        return candidates.FirstOrDefault(File.Exists);
    }

    /// Show a file in Explorer (or Finder), selected.
    public static void Reveal(string path)
    {
        try
        {
            if (IsWindows) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { "-R", path });
            else Process.Start("xdg-open", new[] { Path.GetDirectoryName(path) ?? path });
        }
        catch { }
    }

    /// Open a file or folder with whatever the system uses for it.
    public static void Open(string path)
    {
        try
        {
            if (IsWindows) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else Process.Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", new[] { path });
        }
        catch { }
    }

    // MARK: the Recycle Bin

    /// The folder a file on that volume is recycled into, or null if the volume has none.
    public static string? TrashFolder(string path)
    {
        if (OperatingSystem.IsWindows()) return RecycleFolder(path);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var t = OperatingSystem.IsMacOS() ? Path.Combine(home, ".Trash") : Path.Combine(home, ".local", "share", "Trash", "files");
        return System.IO.Directory.Exists(t) ? t : null;
    }

    /// Move a file to the Recycle Bin and say where it went, so it can be put back.
    /// Throws if it cannot be recycled — it is never deleted outright instead.
    public static string Trash(string path)
    {
        if (OperatingSystem.IsWindows()) return Recycle(path);
        var folder = TrashFolder(path) ?? throw new IOException("there is no Trash for this file");
        var name = Path.GetFileName(path);
        var dest = Path.Combine(folder, name);
        for (var i = 2; File.Exists(dest) || System.IO.Directory.Exists(dest); i++)
            dest = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} {i}{Path.GetExtension(name)}");
        File.Move(path, dest);
        return dest;
    }

    /// Bring a recycled file back to `original`. Never overwrites.
    public static void Untrash(string trashPath, string original)
    {
        var dir = Path.GetDirectoryName(original);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        File.Move(trashPath, original, false);
        if (IsWindows)
        {
            // $Rxxxxxx.jpg has a record beside it, $Ixxxxxx.jpg; without its file it is an empty entry in the bin
            var name = Path.GetFileName(trashPath);
            if (name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(Path.Combine(Path.GetDirectoryName(trashPath)!, "$I" + name[2..])); } catch { }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? RecycleFolder(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return null;
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (sid == null) return null;
            var dir = Path.Combine(root, "$Recycle.Bin", sid);
            return System.IO.Directory.Exists(dir) ? dir : null;
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    // Natural packing: shellapi.h packs this to 8 on 64-bit Windows (24 bytes) and to 1
    // only on 32-bit, which PhotoMerge does not ship. Packed to 1 here, the call fails.
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public uint cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? root, ref SHQUERYRBINFO info);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400,
                         FOF_WANTNUKEWARNING = 0x4000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, int size);

    /// Why Windows would delete `size` bytes on this drive for good instead of recycling
    /// them, or null. The drive's Recycle Bin settings (Properties of the Recycle Bin):
    /// "Don't move files to the Recycle Bin", and its maximum size — a file larger than
    /// that is deleted outright, with no error.
    [SupportedOSPlatform("windows")]
    private static string? WouldNotRecycle(string root, long size)
    {
        try
        {
            var guid = new StringBuilder(64);
            if (!GetVolumeNameForVolumeMountPointW(root, guid, guid.Capacity)) return null;
            // "\\?\Volume{…}\" → "{…}"
            var v = guid.ToString();
            var at = v.IndexOf('{'); var end = v.IndexOf('}');
            if (at < 0 || end < at) return null;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + v[at..(end + 1)]);
            if (key == null) return null;
            if (key.GetValue("NukeOnDelete") is int nuke && nuke != 0)
                return "this drive's Recycle Bin is set to delete files at once, so the file would be deleted for good";
            if (key.GetValue("MaxCapacity") is int mb && mb > 0 && size > (long)mb * 1024 * 1024)
                return "the file is larger than this drive's Recycle Bin can hold, so it would be deleted for good";
        }
        catch { }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string Recycle(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        // A network share or a memory card has no Recycle Bin: Windows would delete
        // the file for good. Refuse, so nothing leaves that cannot be put back.
        DriveType kind;
        try { kind = new DriveInfo(root).DriveType; } catch { kind = DriveType.Unknown; }
        if (kind != DriveType.Fixed) throw new IOException("this drive has no Recycle Bin, so the file would be deleted for good");
        var q = new SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>() };
        var hr = SHQueryRecycleBinW(root, ref q);
        if (hr != 0) throw new IOException($"this drive has no Recycle Bin (0x{hr:X8})");

        var size = new FileInfo(full).Length;
        // Windows deletes for good, silently, what its Recycle Bin will not take: refuse
        // first, so a file is recycled or left where it is — never gone without a word.
        if (WouldNotRecycle(root, size) is { } why) throw new IOException(why);
        var before = DateTime.UtcNow.AddSeconds(-2);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = full + "\0\0",
            // FOF_WANTNUKEWARNING: should Windows still find it cannot recycle the file (a
            // setting not read above), it asks before deleting instead of deleting
            // silently; declining leaves the file, and this throws below
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING),
        };
        var rc = SHFileOperationW(ref op);
        if (rc != 0 || op.fAnyOperationsAborted) throw new IOException($"Windows could not recycle it (code {rc})");
        if (File.Exists(full)) throw new IOException("Windows did not recycle it");
        // Where it went is returned when known; Tidy finds it by size and hash when it is not.
        return FindRecycled(full, size, before) ?? "";
    }

    /// The `$R…` file a recycled path became, read from the bin's `$I…` records.
    [SupportedOSPlatform("windows")]
    private static string? FindRecycled(string original, long size, DateTime notBefore)
    {
        var folder = RecycleFolder(original);
        if (folder == null) return null;
        string? best = null; var bestAt = DateTime.MinValue;
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFiles("$I*"))
            {
                if (info.LastWriteTimeUtc < notBefore) continue;
                var rec = ReadRecycleRecord(info.FullName);
                if (rec == null || rec.Value.Size != size) continue;
                if (!string.Equals(rec.Value.Path, original, StringComparison.OrdinalIgnoreCase)) continue;
                var r = Path.Combine(folder, "$R" + info.Name[2..]);
                if (File.Exists(r) && info.LastWriteTimeUtc >= bestAt) { best = r; bestAt = info.LastWriteTimeUtc; }
            }
        }
        catch { }
        return best;
    }

    /// A `$I` record: version, the file's size, when it was deleted, and where it was.
    public static (long Size, string Path)? ReadRecycleRecord(string file)
    {
        try
        {
            var b = File.ReadAllBytes(file);
            if (b.Length < 28) return null;
            var version = BitConverter.ToInt64(b, 0);
            var size = BitConverter.ToInt64(b, 8);
            string path;
            if (version == 2)
            {
                var chars = BitConverter.ToInt32(b, 24);
                if (chars <= 0 || 28 + chars * 2 > b.Length) return null;
                path = Encoding.Unicode.GetString(b, 28, chars * 2);
            }
            else path = Encoding.Unicode.GetString(b, 24, b.Length - 24);
            var nul = path.IndexOf('\0');
            if (nul >= 0) path = path[..nul];
            return (size, path);
        }
        catch { return null; }
    }
}
