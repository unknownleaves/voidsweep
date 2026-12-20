using System.Text;
using Microsoft.Win32;

namespace Voidsweep.Core;

public enum Verdict { LikelyUnused, NotSure, InUse }

public static class Usage
{
    public static (Verdict Verdict, string Why) Judge(bool running, DateTime? lastUsed, DateTime? installed,
        bool support, bool hasService, bool serviceRunning, bool hasPrograms, bool haveRecords, DateTime now, int unusedDays)
    {
        if (running) return (Verdict.InUse, "Running right now");
        if (lastUsed is { } u && (now - u).TotalDays < unusedDays) return (Verdict.InUse, $"Opened {Format.Ago(u, now)}");
        if (support) return (Verdict.NotSure, "Other apps may depend on this");
        if (serviceRunning) return (Verdict.NotSure, "Its background service is running" + (lastUsed is { } l ? $". Last opened {Format.Ago(l, now)}" : ""));
        if (lastUsed is { } old) return (Verdict.LikelyUnused, $"Last opened {Format.Ago(old, now)}");
        if (hasService) return (Verdict.NotSure, "Has a background service, so it may be in use without being opened");
        if (!hasPrograms) return (Verdict.NotSure, "Voidsweep could not find the program to check");
        if (!haveRecords) return (Verdict.NotSure, "Windows has no launch records on this PC");
        if (installed is not { } i) return (Verdict.NotSure, "No record of it being opened, and no install date");
        if ((now - i).TotalDays < unusedDays) return (Verdict.NotSure, $"Installed {Format.Ago(i, now)}, with no record of it being opened yet");
        return (Verdict.LikelyUnused, $"Installed {Format.Ago(i, now)}, with no record of it being opened");
    }

    public static string Rot13(string s) => string.Create(s.Length, s, (d, src) =>
    {
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            d[i] = c is >= 'a' and <= 'z' ? (char)((c - 'a' + 13) % 26 + 'a') : c is >= 'A' and <= 'Z' ? (char)((c - 'A' + 13) % 26 + 'A') : c;
        }
    });

    /// <summary>Reads one UserAssist record: an encoded name plus a 72-byte value with the last launch time at byte 60.</summary>
    public static (string Target, DateTime When)? DecodeUserAssist(string name, byte[]? data, IReadOnlyDictionary<string, string> folders)
    {
        if (data is not { Length: >= 68 }) return null;
        long t = BitConverter.ToInt64(data, 60);
        if (t <= 0 || t > DateTime.UtcNow.AddDays(2).ToFileTimeUtc()) return null;
        var s = Rot13(name);
        if (s.StartsWith("UEME_")) return null;
        if (s.Length > 38 && s[0] == '{' && folders.TryGetValue(s[..38].ToUpperInvariant(), out var f)) s = f + s[38..];
        return (s, DateTime.FromFileTimeUtc(t));
    }

    static readonly HashSet<string> TooCommon = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup.exe", "update.exe", "updater.exe", "install.exe", "installer.exe", "launcher.exe", "launch.exe", "app.exe", "main.exe", "game.exe",
        "java.exe", "javaw.exe", "python.exe", "pythonw.exe", "node.exe", "helper.exe", "service.exe", "server.exe", "client.exe", "start.exe", "7z.exe", "ffmpeg.exe",
    };
    public static bool NameIsDistinctive(string exe) => !TooCommon.Contains(exe)
        && !exe.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && !exe.Contains("crash", StringComparison.OrdinalIgnoreCase)
        && !exe.Contains("update", StringComparison.OrdinalIgnoreCase) && !exe.Contains("redist", StringComparison.OrdinalIgnoreCase);

    public static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}

/// <summary>Everything Windows remembers about which programs were opened and when.</summary>
public sealed class LaunchRecords
{
    readonly Dictionary<string, DateTime> _paths = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _shortcuts = [];
    readonly Dictionary<string, DateTime> _packages = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _prefetch = new(StringComparer.OrdinalIgnoreCase);
    List<string> _running = [];
    public bool Any => _paths.Count + _prefetch.Count > 0;

    static void Note(Dictionary<string, DateTime> d, string k, DateTime t) { if (!d.TryGetValue(k, out var o) || o < t) d[k] = t; }

    public void AddLaunch(string target, DateTime when)
    {
        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            Note(_shortcuts, Usage.Key(target[(target.LastIndexOf('\\') + 1)..^4]), when);
        else if (PathGuard.Normalize(target) is { } p) Note(_paths, p, when);
        else if (target.IndexOf('_') is > 0 and var u && !target.Contains('\\'))
        {
            var pkg = target.Split('!')[0];
            // BAM stores the full package name, UserAssist the family name. Reduce both to the family name.
            var parts = pkg.Split('_');
            Note(_packages, parts.Length >= 5 ? parts[0] + "_" + parts[^1] : pkg, when);
        }
    }
    public void AddPrefetch(string file, DateTime when)
    {
        int dash = file.LastIndexOf('-');
        if (dash > 0) Note(_prefetch, file[..dash], when);
    }

    public List<string> Running(string? folder) => folder == null ? [] : [.. _running.Where(r => PathGuard.Within(r, folder))];

    public DateTime? LastUse(string name, string? folder, string? program, string? package, IEnumerable<string> programNames)
    {
        DateTime? best = null;
        void See(DateTime t) { if (best == null || t > best) best = t; }
        if (package != null) { if (_packages.TryGetValue(package, out var t)) See(t); return best; }
        foreach (var (p, t) in _paths)
            if ((folder != null && PathGuard.Within(p, folder) && !Path.GetFileName(p.Replace('\\', '/')).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                || (program != null && PathGuard.Same(p, program))) See(t);
        if (_shortcuts.TryGetValue(Usage.Key(name), out var s)) See(s);
        foreach (var exe in programNames)
            if (Usage.NameIsDistinctive(exe) && _prefetch.TryGetValue(exe.Length > 29 ? exe[..29] : exe, out var t)) See(t);
        return best;
    }

    public static LaunchRecords Read()
    {
        var r = new LaunchRecords { _running = Programs.RunningPaths() };
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var folders = new Dictionary<string, string>
        {
            ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = F(Environment.SpecialFolder.ProgramFiles),
            ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = F(Environment.SpecialFolder.ProgramFilesX86),
            ["{905E63B6-C1BF-494E-B29C-65B732D3D21A}"] = F(Environment.SpecialFolder.ProgramFiles),
            ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = F(Environment.SpecialFolder.System),
            ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = F(Environment.SpecialFolder.Windows),
        };
        try
        {
            using var ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            foreach (var g in ua?.GetSubKeyNames() ?? [])
            {
                using var c = ua!.OpenSubKey(g + @"\Count");
                foreach (var n in c?.GetValueNames() ?? [])
                    if (Usage.DecodeUserAssist(n, c!.GetValue(n) as byte[], folders) is var (target, when)) r.AddLaunch(target, when);
            }
        }
        catch { }
        try
        {
            var dos = WindowsPaths.DeviceResolver();
            using var bam = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings");
            foreach (var sid in bam?.GetSubKeyNames() ?? [])
            {
                using var k = bam!.OpenSubKey(sid);
                foreach (var n in k?.GetValueNames() ?? [])
                    if (k!.GetValue(n) is byte[] { Length: >= 8 } b && BitConverter.ToInt64(b) is > 0 and var t)
                        r.AddLaunch(n.StartsWith('\\') ? dos(n) ?? n : n, DateTime.FromFileTimeUtc(t));
            }
        }
        catch { }
        try
        {
            foreach (var f in new DirectoryInfo(Path.Combine(F(Environment.SpecialFolder.Windows), "Prefetch")).EnumerateFiles("*.pf"))
                r.AddPrefetch(Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTimeUtc);
        }
        catch { }
        return r;
    }
}
