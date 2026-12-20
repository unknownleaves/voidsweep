using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Voidsweep.Core;

if (args.Contains("--time"))
{
    WindowsLockBreaker.EnableRights();
    void Go(string dir, bool no)
    {
        Scanner.NoSize = no; Scanner.TSize = Scanner.NSize = Scanner.TRead = Scanner.NDir = Scanner.NLink = 0;
        var w = Stopwatch.StartNew(); var n = Scanner.ScanAsync(dir, new(), default).Result; double f = Stopwatch.Frequency;
        Console.WriteLine($"{dir} nosize={no} {w.Elapsed.TotalSeconds:0.0}s files={n.Files} dirs={Scanner.NDir} read={Scanner.TRead / f:0.0}s sizecalls={Scanner.NSize} sizetime={Scanner.TSize / f:0.0}s links={Scanner.NLink} cpu={Environment.ProcessorCount} procCpu={Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds:0.0}");
    }
    Go(@"C:\Program Files", true); Go(@"C:\Program Files", true); Go(@"C:\Program Files", false); Go(@"C:\Windows", false); Go(@"C:\Windows", false); Go(@"C:\Windows", true);
    return 0;
}
int passed = 0, failed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"ok    {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}\n      {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
}
void Eq<T>(T want, T got) { if (!EqualityComparer<T>.Default.Equals(want, got)) throw new Exception($"wanted <{want}> got <{got}>"); }
void True(bool b, string what = "condition") { if (!b) throw new Exception("not true: " + what); }

var temp = Directory.CreateTempSubdirectory("voidsweep-test-").FullName;
string Make(string rel, int bytes = 10)
{
    var p = Path.Combine(temp, rel.Replace('/', Path.DirectorySeparatorChar));
    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
    File.WriteAllBytes(p, new byte[bytes]);
    return p;
}

var guard = new PathGuard([@"C:\Windows", @"C:\ProgramData\Microsoft", @"C:\Program Files\Voidsweep", @"C:\Program Files\WindowsApps"],
    [@"C:\Program Files", @"C:\Users\bob", @"C:\Users\bob\Downloads", @"C:\Users\bob\AppData\Local"], @"C:\Users",
    p => p.StartsWith(@"C:\PROGRA~1") ? @"\\?\C:\Program Files" + p[11..] : p.StartsWith(@"D:\link") ? @"\\?\C:\Windows" + p[7..] : p);

Test("guard blocks what Windows needs", () =>
{
    foreach (var p in new[] { @"C:\", "C:", @"D:\", @"C:\Windows", @"c:\WINDOWS\System32\a.dll", "C:/Windows/", @"C:\Windows.", @"C:\Windows ", @"C:\Windows \System32", @"C:\x\..\Windows",
        @"\\?\C:\Windows\notepad.exe", @"\\.\C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", @"C:\ProgramData\Microsoft\x", @"C:\Users", @"C:\Users\bob",
        @"C:\Users\alice", @"C:\Users\bob\AppData", @"C:\Users\bob\Downloads", @"C:\pagefile.sys", @"D:\System Volume Information\x", @"D:\$RECYCLE.BIN", @"D:\Windows\x", @"C:\bootmgr",
        @"C:\PROGRA~1", @"D:\link", @"D:\link\System32", @"\\server\share\x", @"C:\Windows::$INDEX_ALLOCATION", "relative", "", @"C:x", @"C:\Program Files\Voidsweep\Voidsweep.exe" })
        True(!guard.IsAllowed(p), "blocked: " + p);
});
Test("guard allows ordinary items", () =>
{
    foreach (var p in new[] { @"C:\Program Files\App", @"C:\PROGRA~1\App", @"C:\Users\bob\Downloads\big.iso", @"C:\Users\bob\AppData\Local\App", @"D:\Games\Thing", @"C:\WindowsOldStuff", @"C:\ProgramData\App", @"C:\Users\alice\Videos\a.mp4" })
        True(guard.IsAllowed(p), "allowed: " + p + " / " + guard.WhyBlocked(p));
});
Test("guard refuses names Windows would mix up", () => True(!guard.IsAllowed(@"D:\stuff\folder."), "trailing dot"));

Test("sizes read naturally", () => { Eq("0 B", Format.Size(0)); Eq("1.0 KB", Format.Size(1024)); Eq("1.5 GB", Format.Size(1610612736)); Eq("1.0 MB", Format.Size(1048575)); Eq("932 GB", Format.Size(1000204886016)); });

Test("treemap fills the area and keeps proportions", () =>
{
    long[] s = [600, 300, 60, 30, 10, 0];
    var b = Treemap.Layout(s, new(5, 7, 100, 50));
    True(Math.Abs(b.Sum(x => x.W * x.H) - 5000) < 0.01);
    True(Math.Abs(b[0].W * b[0].H - 3000) < 0.01);
    True(b.Take(5).All(x => x.X >= 4.999 && x.Y >= 6.999 && x.X + x.W <= 105.001 && x.Y + x.H <= 57.001));
    Eq(0, Treemap.Layout([], new(0, 0, 10, 10)).Length);
});

Test("uninstall commands parse", () =>
{
    Eq(new ParsedCommand(@"C:\a b\u.exe", "/S"), CommandLine.Parse("\"C:\\a b\\u.exe\" /S")!);
    Eq(new ParsedCommand(@"C:\Program Files\X\un.exe", "/S -x"), CommandLine.Parse(@"C:\Program Files\X\un.exe /S -x")!);
    Eq(new ParsedCommand(@"C:\a.exe b\un.exe", "/q"), CommandLine.Parse(@"C:\a.exe b\un.exe /q", f => f == @"C:\a.exe b\un.exe")!);
    Eq<ParsedCommand?>(null, CommandLine.Parse("  "));
    var g = "{0F1B7A8C-1111-2222-3333-444455556666}";
    Eq(new ParsedCommand("msiexec.exe", $"/x {g} /qn /norestart"), CommandLine.Uninstaller(null, "MsiExec.exe /I" + g, true, g)!);
    Eq(@"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", CommandLine.Uninstaller(null, "\"C:\\x\\unins000.exe\"", false, "k")!.Arguments);
    Eq("/quiet", CommandLine.Uninstaller("\"C:\\x\\u.exe\" /quiet", "\"C:\\x\\u.exe\"", false, "k")!.Arguments);
    Eq("", CommandLine.Uninstaller(null, "\"C:\\x\\u.exe\"", false, "k")!.Arguments);
});

var now = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
Test("verdicts need evidence", () =>
{
    Verdict J(bool run = false, int? used = null, int? inst = 500, bool sup = false, bool bg = false, bool prog = true, bool rec = true) =>
        Usage.Judge(run, used is { } u ? now.AddDays(-u) : null, inst is { } i ? now.AddDays(-i) : null, sup, bg, prog, rec, now, 90).Verdict;
    Eq(Verdict.InUse, J(run: true, used: 900)); Eq(Verdict.InUse, J(used: 5)); Eq(Verdict.LikelyUnused, J(used: 200));
    Eq(Verdict.LikelyUnused, J()); Eq(Verdict.NotSure, J(inst: 10)); Eq(Verdict.NotSure, J(inst: null)); Eq(Verdict.NotSure, J(sup: true, used: 400));
    Eq(Verdict.NotSure, J(bg: true)); Eq(Verdict.NotSure, J(prog: false)); Eq(Verdict.NotSure, J(rec: false));
});
Test("launch records decode and match", () =>
{
    var data = new byte[72]; BitConverter.GetBytes(now.ToFileTimeUtc()).CopyTo(data, 60);
    var d = Usage.DecodeUserAssist(Usage.Rot13(@"{6D809377-6AF0-444B-8957-A3773F02200E}\App\App.exe"), data, new Dictionary<string, string> { ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = @"C:\Program Files" })!.Value;
    Eq(@"C:\Program Files\App\App.exe", d.Target); Eq(now, d.When);
    Eq(null, Usage.DecodeUserAssist("x", new byte[16], new Dictionary<string, string>()));
    var r = new LaunchRecords();
    r.AddLaunch(d.Target, now); r.AddLaunch(@"{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}\Cool Player.lnk", now.AddDays(-3));
    r.AddLaunch("Pub.Thing_8wekyb3d8bbwe!App", now.AddDays(-4)); r.AddLaunch("Pub.Other_1.0.0.0_x64__abc", now.AddDays(-5));
    r.AddPrefetch("FOOBAR.EXE-1A2B3C4D", now.AddDays(-6)); r.AddPrefetch("SETUP.EXE-1A2B3C4D", now);
    Eq(now, r.LastUse("App", @"C:\Program Files\App", null, null, [])); Eq(null, r.LastUse("Ap", @"C:\Program Files\Ap", null, null, []));
    Eq(now.AddDays(-3), r.LastUse("Cool Player", null, null, null, [])); Eq(now.AddDays(-4), r.LastUse("T", null, null, "Pub.Thing_8wekyb3d8bbwe", []));
    Eq(now.AddDays(-5), r.LastUse("O", null, null, "Pub.Other_abc", []));
    Eq(now.AddDays(-6), r.LastUse("F", null, null, null, ["foobar.exe"])); Eq(null, r.LastUse("S", null, null, null, ["setup.exe"]));
});
Test("app folders are found safely", () =>
{
    Eq(@"C:\Program Files\App", AppCatalog.FindFolder("\"C:\\Program Files\\App\\\"", null, null, guard));
    Eq(null, AppCatalog.FindFolder(@"C:\Program Files", null, null, guard)); Eq(null, AppCatalog.FindFolder(@"C:\", null, null, guard));
    Eq(@"D:\Apps\X", AppCatalog.FindFolder(null, @"D:\Apps\X\x.exe,0", null, guard));
    Eq(null, AppCatalog.FindFolder(null, null, new(@"C:\ProgramData\Package Cache\{1}\s.exe", ""), guard));
    Eq(null, AppCatalog.FindFolder(null, @"C:\Windows\Installer\x.ico", new("msiexec.exe", ""), guard));
    var a = new InstalledApp { Name = "A", Folder = @"C:\Program Files\Adobe" }; var b = new InstalledApp { Name = "B", Folder = @"C:\Program Files\Adobe\B" };
    Eq("B", AppRemover.SharedWith(a, [a, b])?.Name); Eq(null, AppRemover.SharedWith(b, [a, b])?.Name);
    True(AppRemover.LooksOwned(@"C:\Program Files\Zed", "Other", [@"C:\Program Files"])); True(!AppRemover.LooksOwned(@"D:\Games", "Cool Player", [""])); True(AppRemover.LooksOwned(@"D:\CoolPlayer", "Cool Player 2", [""]));
    True(AppCatalog.IsHardwareDriver("NVIDIA Graphics Driver 560", "NVIDIA Corporation")); True(!AppCatalog.IsHardwareDriver("Driver Booster", "IObit"));
    True(AppCatalog.IsSupport("Microsoft Visual C++ 2022 Redistributable")); True(!AppCatalog.IsSupport("VLC media player"));
});
Test("apps without a folder are found by shortcut", () =>
{
    var m = new Dictionary<string, string> { ["googlechrome"] = "c", ["r462"] = "r", ["vim"] = "v" };
    Eq("c", AppCatalog.ByShortcut("Google Chrome", m)); Eq("c", AppCatalog.ByShortcut("Google Chrome (64-bit) 131.0.1", m)); Eq(null, AppCatalog.ByShortcut("Chrome", m)); Eq(null, AppCatalog.ByShortcut("Go", m));
});
Test("cloud-only files take no space", () => { Eq(0L, Scanner.LocalSize(500, (FileAttributes)0x400000)); Eq(500L, Scanner.LocalSize(500, FileAttributes.Archive)); });

Test("scan totals match the disk, links are not followed", () =>
{
    Make("scan/big.mp4", 3 << 20); Make("scan/a/mid.zip", 2 << 20); Make("scan/a/b/small.txt", 100); Make("scan/.hidden", 50); Make("elsewhere/huge.bin", 5 << 20);
    if (OperatingSystem.IsWindows()) Process.Start("cmd", $"/c mklink /J \"{temp}\\scan\\jump\" \"{temp}\\elsewhere\"")!.WaitForExit();
    else Directory.CreateSymbolicLink(Path.Combine(temp, "scan/jump"), Path.Combine(temp, "elsewhere"));
    var p = new ScanProgress();
    var root = Scanner.ScanAsync(Path.Combine(temp, "scan"), p, default).Result;
    Eq((5L << 20) + 150, root.Size); Eq(4L, root.Files); Eq(4L, p.Files); Eq("big.mp4", root.Children[0].Name); Eq(FileKind.Video, root.Kind);
    var top = Scanner.Largest([root], 1); Eq("big.mp4", top[0].Name); Eq(Path.Combine(temp, "scan", "big.mp4"), top[0].FullPath);
    var mid = root.Children[1].Children[0]; mid.Remove(); Eq((3L << 20) + 150, root.Size); Eq(3L, root.Files);
    Eq((5L << 20) + 150, Scanner.Measure(Path.Combine(temp, "scan")));
});
Test("scan can be cancelled", () =>
{
    var c = new CancellationTokenSource(); c.Cancel();
    try { Scanner.ScanAsync(temp, new(), c.Token).Wait(); throw new Exception("did not cancel"); } catch (AggregateException e) when (e.InnerException is OperationCanceledException) { }
});
Test("delete removes a tree but never a link's target", () =>
{
    Make("del/x/y/1.bin", 100); Make("del/2.bin", 50); var keep = Make("target/keep.txt");
    if (OperatingSystem.IsWindows()) Process.Start("cmd", $"/c mklink /J \"{temp}\\del\\jump\" \"{temp}\\target\"")!.WaitForExit();
    else Directory.CreateSymbolicLink(Path.Combine(temp, "del/jump"), Path.Combine(temp, "target"));
    File.SetAttributes(Path.Combine(temp, "del", "2.bin"), FileAttributes.ReadOnly);
    var r = new ForceDeleter(_ => null, null).Delete(Path.Combine(temp, "del"));
    True(r.Complete, string.Join(";", r.Failed)); Eq(150L, r.Freed); True(!Directory.Exists(Path.Combine(temp, "del"))); True(File.Exists(keep), "link target kept");
});
Test("delete re-checks the guard", () =>
{
    var f = Make("guarded.txt"); var r = new ForceDeleter(_ => "no", null).Delete(f);
    True(!r.Complete && File.Exists(f));
});

if (OperatingSystem.IsWindows()) WindowsTests();
else Console.WriteLine("skip  Windows-only tests");
try { Directory.Delete(temp, true); } catch { }
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

void WindowsTests()
{
    WindowsLockBreaker.EnableRights();
    var pc = PathGuard.ForThisPc(@"C:\Program Files\Voidsweep");
    var breaker = new WindowsLockBreaker();
    var force = new ForceDeleter(p => pc.WhyBlocked(p) ?? Services.DriverInside(p), breaker);
    var work = @"C:\vs-work"; Directory.CreateDirectory(work);
    string W(string rel, int n = 1000) { var p = Path.Combine(work, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[n]); return p; }

    Test("win: real system paths are blocked, however spelled", () =>
    {
        foreach (var p in new[] { @"C:\Windows\System32\drivers", @"C:\PROGRA~1", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"C:\Users\Public", @"C:\ProgramData\Microsoft\Windows" })
            True(!pc.IsAllowed(p), p);
        Process.Start("cmd", $"/c mklink /J \"{work}\\tosys\" C:\\Windows")!.WaitForExit();
        True(!pc.IsAllowed(work + @"\tosys\System32"), "through a junction");
        True(pc.IsAllowed(work + @"\tosys"), "the junction itself: " + pc.WhyBlocked(work + @"\tosys"));
        True(force.Delete(work + @"\tosys").Complete); True(Directory.Exists(@"C:\Windows\System32"));
    });
    Test("win: file open in another program is closed and deleted", () =>
    {
        var f = W("locked.bin");
        var p = Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -Command \"$s=[IO.File]::Open('{f}','Open','Read','None'); Start-Sleep 120\"") { UseShellExecute = false })!;
        for (int i = 0; i < 100; i++) { try { using var s = File.OpenRead(f); } catch { break; } Thread.Sleep(200); }
        var r = force.Delete(f);
        True(r.Complete && r.AtRestart.Count == 0 && !File.Exists(f), $"complete {r.Complete} restart {r.AtRestart.Count}"); True(p.HasExited);
    });
    Test("win: running program and its folder are deleted", () =>
    {
        Directory.CreateDirectory(work + @"\run"); File.Copy(@"C:\Windows\System32\PING.EXE", work + @"\run\busy.exe");
        using var p = Process.Start(new ProcessStartInfo(work + @"\run\busy.exe", "-n 100 127.0.0.1") { UseShellExecute = false })!; Thread.Sleep(500);
        var r = force.Delete(work + @"\run"); True(r.Complete && !Directory.Exists(work + @"\run"), string.Join(";", r.Failed) + r.AtRestart.Count);
    });
    Test("win: items that deny everyone are taken over", () =>
    {
        var f = W(@"deny\inner\a.bin"); var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        foreach (var d in new[] { work + @"\deny\inner", work + @"\deny" })
        { var di = new DirectoryInfo(d); var s = di.GetAccessControl(); s.AddAccessRule(new(everyone, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny)); di.SetAccessControl(s); }
        var r = force.Delete(work + @"\deny"); True(r.Complete && !Directory.Exists(work + @"\deny"), string.Join(";", r.Failed));
    });
    Test("win: very long paths", () =>
    {
        var deep = work + @"\long"; for (int i = 0; i < 12; i++) deep += @"\" + new string('n', 40);
        Directory.CreateDirectory(deep); File.WriteAllText(deep + @"\f.txt", "x");
        Eq(1L, Scanner.ScanAsync(work + @"\long", new(), default).Result.Files);
        True(force.Delete(work + @"\long").Complete && !Directory.Exists(work + @"\long"));
    });
    Test("win: a file this process holds is queued for restart", () =>
    {
        var f = W("held.bin"); using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
        var r = force.Delete(f); True(r.Complete && r.AtRestart.Count == 1);
    });
    Test("win: whole app removal, with a broken uninstaller", () =>
    {
        var dir = @"C:\Program Files\VsFakeApp"; Directory.CreateDirectory(dir);
        File.Copy(@"C:\Windows\System32\PING.EXE", dir + @"\vsfake.exe", true); File.WriteAllBytes(dir + @"\data.bin", new byte[2 << 20]);
        File.WriteAllText(dir + @"\un.cmd", "exit /b 3");
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VsFakeApp";
        using (var k = Registry.LocalMachine.CreateSubKey(key))
        {
            k.SetValue("DisplayName", "Vs Fake App"); k.SetValue("DisplayIcon", dir + @"\vsfake.exe,0"); k.SetValue("InstallDate", "20240101");
            k.SetValue("UninstallString", $"\"C:\\Windows\\System32\\cmd.exe\" /c \"{dir}\\un.cmd\"");
        }
        using (var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run")) k.SetValue("VsFake", $"\"{dir}\\vsfake.exe\" -t");
        Process.Start("sc.exe", $"create VsFakeSvc binPath= \"\\\"{dir}\\vsfake.exe\\\" -svc\"")!.WaitForExit();
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var lnk = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) + @"\Vs Fake App.lnk"; var sc = sh.CreateShortcut(lnk); sc.TargetPath = dir + @"\vsfake.exe"; sc.Save();
        using var busy = Process.Start(new ProcessStartInfo(dir + @"\vsfake.exe", "-n 200 127.0.0.1") { UseShellExecute = false })!;

        var apps = AppCatalog.Read(pc); var app = apps.Single(a => a.Name == "Vs Fake App"); Eq(dir, app.Folder);
        AppCatalog.Inspect([app], 90, default); Eq(Verdict.InUse, app.Verdict); True(app.Size >= 2 << 20);
        var remover = new AppRemover(pc, force); var plan = remover.Plan(app, apps);
        foreach (var kind in new[] { PartKind.Uninstaller, PartKind.Folder, PartKind.Service, PartKind.Startup, PartKind.Shortcut, PartKind.Entry }) True(plan.Parts.Any(x => x.Kind == kind), "plan has " + kind);
        var r = remover.Execute(plan, (_, _) => { }, default, default);
        True(r.Complete, string.Join(";", r.Failed)); True(!Directory.Exists(dir), "folder"); True(!File.Exists(lnk), "shortcut");
        using var gone = Registry.LocalMachine.OpenSubKey(key); True(gone == null, "entry");
        using var run = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"); True(run?.GetValue("VsFake") == null, "startup");
        True(!Services.All().Any(s => s.Name == "VsFakeSvc"), "service"); True(busy.HasExited, "closed");
    });
    Test("win: app catalogue reads this PC", () =>
    {
        var apps = AppCatalog.Read(pc); True(apps.Count > 5, "count " + apps.Count); AppCatalog.Inspect(apps, 90, default);
        foreach (var a in apps.OrderByDescending(a => a.Size).Take(40)) Console.WriteLine($"      {a.Verdict,-12} {Format.Size(a.Size),8}  {a.Name} | {a.Folder} | {a.Why}");
        True(apps.All(a => a.Folder == null || a.IsStore || pc.IsAllowed(a.Folder)));
    });
    try { Directory.Delete(work, true); } catch { }
}
