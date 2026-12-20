using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Voidsweep.Core;

public sealed class InstalledApp
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public string? Folder { get; set; }
    public string? Program { get; set; }
    public DateTime? Installed { get; set; }
    public long Size { get; set; }
    public string? UninstallCommand { get; init; }
    public string? QuietCommand { get; init; }
    public bool IsMsi { get; init; }
    public string KeyName { get; init; } = "";
    /// <summary>Hive, 32/64-bit view and path of the installed-apps entry.</summary>
    public (RegistryHive Hive, RegistryView View, string Path)? Entry { get; init; }
    public string? PackageFullName { get; init; }
    public string? PackageFamily { get; init; }
    public bool IsStore => PackageFullName != null;
    public DateTime? LastUsed { get; set; }
    public Verdict Verdict { get; set; } = Verdict.NotSure;
    public string Why { get; set; } = "";
    /// <summary>Set when Voidsweep refuses to remove this app.</summary>
    public string? Blocked { get; set; }
    public string Drive => (Folder ?? Program) is { Length: > 1 } p ? p[..2].ToUpperInvariant() : "";
}

public static partial class AppCatalog
{
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    [GeneratedRegex(@"redistributable|software development kit|\bruntime\b|\bsdk\b|webview2|\.net\b|\bframework\b|\bvulkan\b|\bopenal\b|\bphysx\b|codec|language pack|targeting pack|host fx", RegexOptions.IgnoreCase)]
    private static partial Regex SupportName();
    [GeneratedRegex(@"\bdrivers?\b|\bchipset\b", RegexOptions.IgnoreCase)] private static partial Regex DriverName();
    [GeneratedRegex(@"nvidia|intel|advanced micro|\bamd\b|realtek|qualcomm|broadcom|synaptics|\belan|mediatek|microsoft|asmedia|dell|lenovo|\bhp\b|hewlett|asus|\bacer\b|samsung|logitech", RegexOptions.IgnoreCase)]
    private static partial Regex HardwareMaker();

    public static bool IsSupport(string name) => SupportName().IsMatch(name);
    public static bool IsHardwareDriver(string name, string publisher) => DriverName().IsMatch(name) && HardwareMaker().IsMatch(publisher);

    /// <summary>Works out an app's folder from its entry. Installer caches and shared places never count.</summary>
    public static string? FindFolder(string? installLocation, string? icon, ParsedCommand? uninstaller, PathGuard guard)
    {
        static string? Dir(string? f) => PathGuard.Normalize(f) is { Length: > 3 } n && n.LastIndexOf('\\') is > 2 and var i ? n[..i] : null;
        bool Good(string? p) => p != null && guard.IsAllowed(p)
            && !p.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase)
            && !p.Contains("InstallShield Installation Information", StringComparison.OrdinalIgnoreCase)
            && !p.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase);
        var loc = PathGuard.Normalize(installLocation?.Trim().Trim('"'));
        if (Good(loc)) return loc;
        var fromIcon = icon == null ? null : Dir(icon.Split(',')[0].Trim().Trim('"'));
        if (Good(fromIcon)) return fromIcon;
        var fromExe = uninstaller is { } u && u.File.Contains('\\') ? Dir(u.File) : null;
        return Good(fromExe) ? fromExe : null;
    }

    public static string? ByShortcut(string appName, IReadOnlyDictionary<string, string> shortcuts)
    {
        var plain = Regex.Replace(appName, @"\(.*?\)", " ");
        foreach (var n in new[] { appName, plain, Regex.Replace(plain, @"\s+v?\d[\d.]*\s*$", "") })
            if (Usage.Key(n) is { Length: >= 3 } k && shortcuts.TryGetValue(k, out var exe)) return exe;
        return null;
    }

    public static List<InstalledApp> Read(PathGuard guard)
    {
        var list = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(UninstallKey);
            foreach (var key in root?.GetSubKeyNames() ?? [])
                try
                {
                    using var k = root!.OpenSubKey(key);
                    if (k == null) continue;
                    string? S(string n) => (k.GetValue(n) as string)?.Trim() is { Length: > 0 } s ? s : null;
                    var name = S("DisplayName");
                    if (name == null || name.Equals("Voidsweep", StringComparison.OrdinalIgnoreCase)) continue;
                    if (k.GetValue("SystemComponent") is 1 || S("ParentKeyName") != null) continue;
                    if (S("ReleaseType") is "Update" or "Hotfix" or "Security Update") continue;
                    var normal = S("UninstallString");
                    var cmd = CommandLine.Parse(normal, File.Exists);
                    var icon = S("DisplayIcon");
                    var folder = FindFolder(S("InstallLocation"), icon, cmd, guard);
                    if (folder != null && !Directory.Exists(folder)) folder = null;
                    if (normal == null && folder == null) continue;
                    if (!seen.Add(name + "|" + S("DisplayVersion") + "|" + folder)) continue;
                    DateTime? installed = DateTime.TryParseExact(S("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d.ToUniversalTime() : null;
                    var iconPath = PathGuard.Normalize(icon?.Split(',')[0].Trim().Trim('"'));
                    var publisher = S("Publisher") ?? "";
                    list.Add(new InstalledApp
                    {
                        Name = name, Publisher = publisher, Version = S("DisplayVersion") ?? "", Folder = folder,
                        Program = iconPath?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true ? iconPath : null,
                        Installed = installed ?? (folder != null ? Directory.GetCreationTimeUtc(folder) : null),
                        Size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0,
                        UninstallCommand = normal, QuietCommand = S("QuietUninstallString"), IsMsi = k.GetValue("WindowsInstaller") is 1,
                        KeyName = key, Entry = (hive, view, UninstallKey + "\\" + key),
                        Blocked = IsHardwareDriver(name, publisher) ? "Your hardware needs this driver" : (key == "Microsoft Edge" || name == "Microsoft Edge") ? "This is part of Windows" : null,
                    });
                }
                catch { }
        }
        // Many apps never record their folder, but their Start menu shortcut leads to it.
        var links = AppRemover.StartMenu();
        foreach (var a in list.Where(a => a.Folder == null))
            if (ByShortcut(a.Name, links) is { } exe)
            {
                a.Program ??= exe;
                a.Folder = FindFolder(null, exe, null, guard);
                if (a.Folder != null) a.Installed ??= Directory.GetCreationTimeUtc(a.Folder);
            }
        list.AddRange(ReadStore());
        return list;
    }

    static List<InstalledApp> ReadStore()
    {
        var list = new List<InstalledApp>();
        try
        {
            var (_, json) = Shell.PowerShell("""
                $n=@{}; try { Get-StartApps | % { $f=($_.AppID -split '!')[0]; if($_.AppID -like '*!*' -and -not $n[$f]){ $n[$f]=$_.Name } } } catch {}
                $r=@(Get-AppxPackage | ? { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' -and $n[$_.PackageFamilyName] } | % {
                  [pscustomobject]@{ Name=$n[$_.PackageFamilyName]; Full=$_.PackageFullName; Family=$_.PackageFamilyName; Dir=$_.InstallLocation; Version="$($_.Version)"; Publisher=$_.Publisher } })
                ConvertTo-Json -InputObject $r -Compress
                """, 60);
            if (json.Trim() is not { Length: > 2 } t) return list;
            foreach (var e in JsonDocument.Parse(t).RootElement.EnumerateArray())
            {
                string G(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                var dir = G("Dir");
                var pub = Regex.Match(G("Publisher"), @"CN=(""[^""]+""|[^,]+)").Groups[1].Value.Trim('"');
                list.Add(new InstalledApp
                {
                    Name = G("Name"), Version = G("Version"), PackageFullName = G("Full"), PackageFamily = G("Family"),
                    Publisher = Guid.TryParse(pub, out _) ? "Microsoft Store" : pub, Folder = dir.Length > 0 ? dir : null,
                    Installed = Directory.Exists(dir) ? Directory.GetCreationTimeUtc(dir) : null,
                });
            }
        }
        catch { }
        return list;
    }

    /// <summary>Fills in real sizes, last use and the verdict.</summary>
    public static void Inspect(IReadOnlyList<InstalledApp> apps, int unusedDays, CancellationToken ct, Func<string, long?>? knownSize = null)
    {
        var records = LaunchRecords.Read();
        var services = Services.All();
        var names = new string[apps.Count][];
        Parallel.For(0, apps.Count, i => names[i] = [.. ProgramNames(apps[i])]);
        // A program name that several apps carry says nothing about which one was opened.
        var shared = names.SelectMany(n => n).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(apps.Select((a, i) => (a, i)), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, item =>
        {
            var app = item.a;
            if (app.Folder != null && (knownSize?.Invoke(app.Folder) ?? Scanner.Measure(app.Folder, ct)) is > 0 and var size) app.Size = size;
            var exes = names[item.i];
            app.LastUsed = records.LastUse(app.Name, app.Folder, app.Program, app.PackageFamily, exes.Where(e => !shared.Contains(e)));
            Judge(app, records, services, exes.Length > 0, unusedDays);
        });
    }

    static void Judge(InstalledApp app, LaunchRecords records, List<ServiceInfo> services, bool hasPrograms, int days)
    {
        var own = services.Where(s => app.Folder != null && PathGuard.Within(s.Path, app.Folder)).Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var running = records.Running(app.Folder);
        (app.Verdict, app.Why) = Usage.Judge(running.Any(r => !own.Contains(r)), app.LastUsed, app.Installed, IsSupport(app.Name) || app.Blocked != null,
            own.Count > 0, running.Any(own.Contains), hasPrograms || app.IsStore || app.Program != null, records.Any, DateTime.UtcNow, days);
        if (app.Blocked != null) app.Why = app.Blocked;
    }

    static List<string> ProgramNames(InstalledApp app)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (app.Program != null) names.Add(app.Program.Split('\\')[^1]);
        if (app.Folder != null && !app.IsStore)
            try
            {
                foreach (var f in Directory.EnumerateFiles(app.Folder, "*.exe", new EnumerationOptions
                { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Take(60)) names.Add(Path.GetFileName(f));
            }
            catch { }
        return [.. names.Where(Usage.NameIsDistinctive)];
    }
}
