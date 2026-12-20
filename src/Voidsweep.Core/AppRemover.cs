using System.Diagnostics;
using Microsoft.Win32;

namespace Voidsweep.Core;

public enum PartKind { Uninstaller, Folder, Service, Startup, Shortcut, Entry, Data, StorePackage }

public sealed class RemovalPart
{
    public required PartKind Kind { get; init; }
    public required string Label { get; init; }
    public string Path { get; init; } = "";
    public string Extra { get; init; } = "";
    public long Size { get; set; }
    public bool Chosen { get; set; } = true;
    public string Note { get; init; } = "";
}

public sealed class RemovalPlan
{
    public required InstalledApp App { get; init; }
    public List<RemovalPart> Parts { get; } = [];
    public string Warning { get; set; } = "";
    public long Size => Parts.Where(p => p.Chosen).Sum(p => p.Size);
}

public sealed class AppRemover(PathGuard guard, ForceDeleter deleter)
{
    static readonly string[] RunKeys = [@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"];

    /// <summary>The folder belongs to more than this app when another app lives in it or shares it.</summary>
    public static InstalledApp? SharedWith(InstalledApp app, IEnumerable<InstalledApp> all) => app.Folder == null ? null :
        all.FirstOrDefault(o => !ReferenceEquals(o, app) && !o.IsStore
            && ((o.Folder != null && PathGuard.Within(o.Folder, app.Folder)) || (o.Program != null && PathGuard.Within(o.Program, app.Folder))));

    /// <summary>A folder outside the usual app locations whose name has nothing to do with the app may hold other things.</summary>
    public static bool LooksOwned(string folder, string appName, IEnumerable<string> appHomes)
    {
        if (appHomes.Any(h => h.Length > 0 && PathGuard.Within(folder, h))) return true;
        var words = appName.Split(' ', '-', '_', '.', ':', '(', ')').Select(Usage.Key).Where(w => w.Length >= 3);
        var leaf = Usage.Key(folder[(folder.LastIndexOf('\\') + 1)..]);
        return words.Any(leaf.Contains);
    }

    static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public RemovalPlan Plan(InstalledApp app, IReadOnlyList<InstalledApp> all)
    {
        var plan = new RemovalPlan { App = app };
        if (app.IsStore)
        {
            plan.Parts.Add(new() { Kind = PartKind.StorePackage, Label = "App and its saved data", Path = app.Folder ?? app.Name, Extra = app.PackageFullName!, Size = app.Size });
            return plan;
        }
        if (CommandLine.Uninstaller(app.QuietCommand, app.UninstallCommand, app.IsMsi, app.KeyName, File.Exists) is { } cmd
            && (!cmd.File.Contains('\\') || File.Exists(cmd.File)))
            plan.Parts.Add(new() { Kind = PartKind.Uninstaller, Label = "Run the app's own uninstaller", Path = cmd.File, Extra = cmd.Arguments });

        var folder = app.Folder;
        if (folder != null)
        {
            var services = Services.All();
            if (SharedWith(app, all) is { } other)
            { plan.Warning = $"Its folder is shared with {other.Name}, so the folder will be kept."; folder = null; }
            else if (guard.WhyBlocked(folder) is { } why) { plan.Warning = $"Its folder will be kept. {why}."; folder = null; }
            else
            {
                bool owned = LooksOwned(folder, app.Name, [F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
                    F(Environment.SpecialFolder.LocalApplicationData), F(Environment.SpecialFolder.ApplicationData), F(Environment.SpecialFolder.CommonApplicationData)]);
                plan.Parts.Add(new() { Kind = PartKind.Folder, Label = "App folder", Path = folder, Size = app.Size, Chosen = owned,
                    Note = owned ? "" : "Check this folder holds only the app before ticking it" });
                foreach (var s in services.Where(s => !s.IsDriver && PathGuard.Within(s.Path, folder)))
                    plan.Parts.Add(new() { Kind = PartKind.Service, Label = "Background service", Path = s.Path, Extra = s.Name });
                foreach (var (hive, key, name) in StartupEntries(folder))
                    plan.Parts.Add(new() { Kind = PartKind.Startup, Label = "Starts with Windows", Path = name, Extra = hive + "|" + key });
                foreach (var l in Shortcuts(folder))
                    plan.Parts.Add(new() { Kind = PartKind.Shortcut, Label = "Shortcut", Path = l });
            }
        }
        else plan.Warning = "Voidsweep could not find this app's folder, so it relies on the app's own uninstaller.";
        if (app.Entry is { } e) plan.Parts.Add(new() { Kind = PartKind.Entry, Label = "Entry in Windows' installed apps list", Path = e.Path });

        var key2 = Usage.Key(app.Name);
        if (key2.Length >= 4)
            foreach (var home in new[] { F(Environment.SpecialFolder.ApplicationData), F(Environment.SpecialFolder.LocalApplicationData), F(Environment.SpecialFolder.CommonApplicationData) })
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(home))
                        if (Usage.Key(Path.GetFileName(d)) == key2 && guard.IsAllowed(d) && (app.Folder == null || (!PathGuard.Within(d, app.Folder) && !PathGuard.Within(app.Folder, d))))
                            plan.Parts.Add(new() { Kind = PartKind.Data, Label = "Saved settings and data", Path = d, Size = Scanner.Measure(d), Chosen = false, Note = "May hold things you want to keep" });
                }
                catch { }
        return plan;
    }

    static IEnumerable<(string Hive, string Key, string Name)> StartupEntries(string folder)
    {
        var found = new List<(string, string, string)>();
        foreach (var (h, root) in new[] { ("HKLM", Registry.LocalMachine), ("HKCU", Registry.CurrentUser) })
            foreach (var key in RunKeys)
                try
                {
                    using var k = root.OpenSubKey(key);
                    foreach (var n in k?.GetValueNames() ?? [])
                        if (k!.GetValue(n) is string v && PathGuard.Normalize(CommandLine.Parse(v, File.Exists)?.File) is { } p && PathGuard.Within(p, folder))
                            found.Add((h, key, n));
                }
                catch { }
        return found;
    }

    static List<string> Shortcuts(string folder) => [.. AllShortcuts().Where(l => PathGuard.Within(l.Target, folder)).Select(l => l.File)];

    /// <summary>Start menu names, simplified, and the program each one opens.</summary>
    public static Dictionary<string, string> StartMenu()
    {
        var map = new Dictionary<string, string>();
        foreach (var (file, target) in AllShortcuts())
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) map.TryAdd(Usage.Key(System.IO.Path.GetFileNameWithoutExtension(file)), target);
        return map;
    }

    static List<(string File, string Target)> AllShortcuts()
    {
        var found = new List<(string, string)>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
            foreach (var dir in new[] { F(Environment.SpecialFolder.CommonPrograms), F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonDesktopDirectory), F(Environment.SpecialFolder.DesktopDirectory) }.Distinct())
                if (Directory.Exists(dir))
                    foreach (var l in Directory.EnumerateFiles(dir, "*.lnk", opts))
                        try { if (PathGuard.Normalize((string)shell.CreateShortcut(l).TargetPath) is { } t) found.Add((l, t)); } catch { }
        }
        catch { }
        return found;
    }

    static bool EntryExists((RegistryHive Hive, RegistryView View, string Path) e)
    {
        using var b = RegistryKey.OpenBaseKey(e.Hive, e.View);
        using var k = b.OpenSubKey(e.Path);
        return k != null;
    }

    /// <param name="skipUninstaller">Cancelled when the user chooses to stop waiting for the app's own uninstaller.</param>
    public DeleteReport Execute(RemovalPlan plan, Action<string, long> progress, CancellationToken skipUninstaller, CancellationToken ct)
    {
        var report = new DeleteReport();
        var app = plan.App;
        bool Has(PartKind k) => plan.Parts.Any(p => p.Kind == k && p.Chosen);
        if (app.Blocked is { } b) { report.Failed.Add((app.Name, b)); return report; }

        if (Has(PartKind.StorePackage))
        {
            progress($"Removing {app.Name}", 0);
            var name = app.PackageFullName!.Replace("'", "''");
            var (code, _) = Shell.PowerShell($"$ErrorActionPreference='Stop'; try {{ Remove-AppxPackage -Package '{name}'; exit 0 }} catch {{ exit 1 }}", 180);
            if (code == 0) { report.Freed += app.Size; report.Deleted++; } else report.Failed.Add((app.Name, "Windows would not remove this Store app"));
            return report;
        }

        var folder = plan.Parts.FirstOrDefault(p => p.Kind == PartKind.Folder);
        long before = folder != null && Directory.Exists(folder.Path) ? Scanner.Measure(folder.Path, ct) : 0;
        if (folder != null) { progress($"Closing {app.Name}", 0); Programs.CloseAllIn(folder.Path); }

        bool uninstalled = false;
        foreach (var u in plan.Parts.Where(p => p.Kind == PartKind.Uninstaller && p.Chosen))
        {
            progress($"Running the uninstaller for {app.Name}", 0);
            uninstalled = RunUninstaller(app, new(u.Path, u.Extra), skipUninstaller, ct);
        }
        if (ct.IsCancellationRequested) { report.Failed.Add((app.Name, "You stopped before this was finished")); return report; }

        bool folderGone = folder == null ? uninstalled : !Directory.Exists(folder.Path);
        if (folder != null && folder.Chosen && !folderGone)
        {
            long left = Scanner.Measure(folder.Path, ct);
            report.Freed += Math.Max(0, before - left);
            if (Services.All().FirstOrDefault(s => s.IsDriver && PathGuard.Within(s.Path, folder.Path)) is { } drv)
                report.Failed.Add((folder.Path, $"Windows still loads a driver from here ({drv.Name}), so the folder was kept"));
            else
            {
                foreach (var s in plan.Parts.Where(p => p.Kind == PartKind.Service && p.Chosen)) { progress($"Removing service {s.Extra}", 0); Services.Remove(s.Extra); }
                Programs.CloseAllIn(folder.Path);
                var r = deleter.Delete(folder.Path, progress, ct);
                report.Add(r);
                folderGone = r.Complete;
            }
        }
        else if (folderGone) report.Freed += before;

        if (folderGone)
        {
            foreach (var s in plan.Parts.Where(p => p.Kind == PartKind.Shortcut && p.Chosen && File.Exists(p.Path)))
                try { File.Delete(s.Path); } catch (Exception e) { report.Failed.Add((s.Path, e.Message)); }
            foreach (var s in plan.Parts.Where(p => p.Kind == PartKind.Startup && p.Chosen))
                try
                {
                    var bits = s.Extra.Split('|');
                    using var k = (bits[0] == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(bits[1], true);
                    k?.DeleteValue(s.Path, false);
                }
                catch (Exception e) { report.Failed.Add((s.Path, e.Message)); }
            if (Has(PartKind.Entry) && app.Entry is { } en && EntryExists(en))
                try { using var root = RegistryKey.OpenBaseKey(en.Hive, en.View); root.DeleteSubKeyTree(en.Path, false); }
                catch (Exception e) { report.Failed.Add((app.Name + " entry", e.Message)); }
        }
        else if (report.Complete)
            report.Failed.Add((app.Name, folder == null ? "Its own uninstaller did not finish, and its folder is unknown"
                : "Its own uninstaller left the app folder in place, and the folder was not ticked"));

        foreach (var d in plan.Parts.Where(p => p.Kind == PartKind.Data && p.Chosen)) report.Add(deleter.Delete(d.Path, progress, ct));
        if (folderGone) report.Deleted = Math.Max(1, report.Deleted);
        return report;
    }

    static bool RunUninstaller(InstalledApp app, ParsedCommand cmd, CancellationToken skip, CancellationToken ct)
    {
        try
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(skip, ct);
            var file = cmd.File.Contains('\\') ? cmd.File : System.IO.Path.Combine(F(Environment.SpecialFolder.System), cmd.File);
            using var p = Process.Start(new ProcessStartInfo(file, cmd.Arguments) { UseShellExecute = false, WorkingDirectory = F(Environment.SpecialFolder.System) });
            if (p == null) return false;
            var until = DateTime.UtcNow.AddMinutes(10);
            while (!p.HasExited)
            {
                if (both.IsCancellationRequested || DateTime.UtcNow > until) { try { p.Kill(true); } catch { } return false; }
                Thread.Sleep(200);
            }
            int code = p.ExitCode;
            // Many uninstallers hand over to a copy of themselves and exit at once, so wait for the entry to go.
            var settle = DateTime.UtcNow.AddSeconds(code == 0 ? 15 : 2);
            while (app.Entry is { } e && EntryExists(e) && !both.IsCancellationRequested && DateTime.UtcNow < until)
            {
                bool helper = Process.GetProcesses().Any(x => { using (x) return x.ProcessName is "Au_" or "Un_A" or "Un_B" || x.ProcessName.StartsWith("_iu", StringComparison.Ordinal); });
                if (!helper && DateTime.UtcNow > settle) break;
                Thread.Sleep(300);
            }
            return app.Entry is { } x2 ? !EntryExists(x2) : code == 0;
        }
        catch { return false; }
    }
}
