using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Voidsweep.Core;

public static unsafe class WindowsPaths
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint sec, uint mode, uint flags, nint template);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char* buf, uint len, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string name, out uint high);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint QueryDosDeviceW(string device, char* buf, uint len);

    internal static string Long(string p) => p.StartsWith(@"\\") ? p : @"\\?\" + p;

    /// <summary>Where a path really is: short names expanded, links in parent folders followed, a link itself left alone.</summary>
    public static string Canonical(string path)
    {
        if (!OperatingSystem.IsWindows()) return path;
        using var h = CreateFileW(Long(path), 0, 7, 0, 3, 0x02000000 | 0x00200000, 0);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is 2 or 3) return path;
            throw new Win32Exception(err);
        }
        var buf = new char[32768];
        fixed (char* b = buf)
        {
            uint n = GetFinalPathNameByHandleW(h, b, (uint)buf.Length, 0);
            if (n == 0 || n >= buf.Length) throw new Win32Exception();
            return new string(b, 0, (int)n);
        }
    }

    public static long SizeOnDisk(string path, long fallback)
    {
        uint low = GetCompressedFileSizeW(Long(path), out uint high);
        return low == uint.MaxValue && Marshal.GetLastWin32Error() != 0 ? fallback : ((long)high << 32) | low;
    }

    /// <summary>Turns \Device\HarddiskVolume3\x into C:\x.</summary>
    public static Func<string, string?> DeviceResolver()
    {
        var map = new List<(string Device, string Drive)>();
        var buf = new char[1024];
        foreach (var d in Environment.GetLogicalDrives())
            fixed (char* b = buf)
                if (QueryDosDeviceW(d[..2], b, 1024) > 0) map.Add((new string(b), d[..2]));
        return p =>
        {
            foreach (var (dev, drive) in map)
                if (p.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase)) return drive + p[dev.Length..];
            return null;
        };
    }
}

public static class Shell
{
    static string System32 => Environment.GetFolderPath(Environment.SpecialFolder.System);

    public static (int Code, string Output) Run(string exe, string args, int seconds)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(System32, exe), args)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 })!;
        var text = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(seconds * 1000)) { try { p.Kill(true); } catch { } return (-1, ""); }
        return (p.ExitCode, text.GetAwaiter().GetResult());
    }

    public static (int Code, string Output) PowerShell(string script, int seconds) =>
        Run(@"WindowsPowerShell\v1.0\powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script)), seconds);
}

public static unsafe class Programs
{
    [DllImport("kernel32", SetLastError = true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle h, uint flags, char* buf, ref uint len);

    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm", "explorer",
        "fontdrvhost", "msmpeng", "nissrv", "securityhealthservice", "memory compression", "secure system", "spoolsv", "sihost",
    };

    static string? PathOf(int id)
    {
        using var h = OpenProcess(0x1000, false, id);
        if (h.IsInvalid) return null;
        var buf = new char[32768]; uint n = (uint)buf.Length;
        fixed (char* b = buf) return QueryFullProcessImageNameW(h, 0, b, ref n) ? new string(b, 0, (int)n) : null;
    }

    public static List<string> RunningPaths()
    {
        var list = new List<string>();
        foreach (var p in Process.GetProcesses()) using (p) if (PathOf(p.Id) is { } s) list.Add(s);
        return list;
    }

    public static bool MayClose(Process p) => p.Id > 4 && p.Id != Environment.ProcessId && !Never.Contains(p.ProcessName);

    /// <summary>Asks politely, waits a moment, then ends the program.</summary>
    public static int CloseAllIn(string folder)
    {
        var found = new List<Process>();
        foreach (var p in Process.GetProcesses())
            if (MayClose(p) && PathOf(p.Id) is { } s && PathGuard.Within(s, folder)) found.Add(p); else p.Dispose();
        foreach (var p in found) try { p.CloseMainWindow(); } catch { }
        var until = DateTime.UtcNow.AddSeconds(3);
        foreach (var p in found)
            using (p)
                try
                {
                    var left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                    if (!p.WaitForExit(Math.Max(0, left))) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
        return found.Count;
    }
}

public sealed unsafe class WindowsLockBreaker : ILockBreaker
{
    [StructLayout(LayoutKind.Sequential)] struct UniqueProcess { public int Id; public System.Runtime.InteropServices.ComTypes.FILETIME Start; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type; public uint Status; public uint Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint h, int flags, char* key);
    [DllImport("rstrtmgr")] static extern int RmEndSession(uint h);
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint h, uint files, string[] names, uint apps, nint a, uint services, nint s);
    [DllImport("rstrtmgr")] static extern int RmGetList(uint h, out uint needed, ref uint count, [In, Out] ProcessInfo[]? apps, ref uint reasons);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileExW(string from, string? to, uint flags);

    public bool Release(string path)
    {
        var key = stackalloc char[33];
        if (RmStartSession(out uint h, 0, key) != 0) return false;
        bool any = false;
        try
        {
            if (RmRegisterResources(h, 1, [path], 0, 0, 0, 0) != 0) return false;
            uint count = 0, reasons = 0;
            if (RmGetList(h, out uint needed, ref count, null, ref reasons) != 234) return false;
            var list = new ProcessInfo[needed + 4];
            count = (uint)list.Length;
            if (RmGetList(h, out _, ref count, list, ref reasons) != 0) return false;
            for (int i = 0; i < count; i++)
            {
                if (list[i].Type == 1000) continue; // Windows marks this one critical
                try
                {
                    using var p = Process.GetProcessById(list[i].Process.Id);
                    var t = list[i].Process.Start;
                    long started = ((long)t.dwHighDateTime << 32) | (uint)t.dwLowDateTime;
                    if (!Programs.MayClose(p) || p.StartTime.ToFileTimeUtc() != started) continue;
                    p.Kill(); p.WaitForExit(4000); any = true;
                }
                catch { }
            }
        }
        finally { RmEndSession(h); }
        return any;
    }

    public bool TakeOwnership(string path, bool folder)
    {
        try
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            FileSystemInfo info = folder ? new DirectoryInfo(path) : new FileInfo(path);
            FileSystemSecurity Blank() => folder ? new DirectorySecurity() : new FileSecurity();
            void Apply(FileSystemSecurity s)
            { if (folder) ((DirectoryInfo)info).SetAccessControl((DirectorySecurity)s); else ((FileInfo)info).SetAccessControl((FileSecurity)s); }
            var own = Blank(); own.SetOwner(admins); Apply(own);
            var acl = Blank();
            acl.SetAccessRuleProtection(true, false); // replaces any deny rules on an item that is about to go
            acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                folder ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            Apply(acl);
            return true;
        }
        catch { return false; }
    }

    public bool DeleteAtRestart(string path) => MoveFileExW(WindowsPaths.Long(path), null, 4);

    [DllImport("advapi32", SetLastError = true)] static extern bool OpenProcessToken(nint p, uint access, out nint token);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string? sys, string name, out long luid);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Privilege { public int Count; public long Luid; public int Attr; }
    [DllImport("advapi32", SetLastError = true)] static extern bool AdjustTokenPrivileges(nint t, bool off, ref Privilege p, int len, nint prev, nint ret);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);

    /// <summary>Switches on rights an administrator already holds, so protected items can be read and taken over.</summary>
    public static void EnableRights()
    {
        if (!OperatingSystem.IsWindows() || !OpenProcessToken(Process.GetCurrentProcess().Handle, 0x28, out var t)) return;
        foreach (var n in new[] { "SeBackupPrivilege", "SeRestorePrivilege", "SeTakeOwnershipPrivilege" })
            if (LookupPrivilegeValueW(null, n, out long id))
            { var p = new Privilege { Count = 1, Luid = id, Attr = 2 }; AdjustTokenPrivileges(t, false, ref p, 0, 0, 0); }
        CloseHandle(t);
    }
}

public sealed record ServiceInfo(string Name, string Path, bool IsDriver);

public static class Services
{
    public static string? CleanImagePath(string? raw, string windows)
    {
        var s = Environment.ExpandEnvironmentVariables(raw ?? "").Trim();
        if (s.Length == 0) return null;
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = windows + s[11..];
        else if (s.StartsWith("system32\\", StringComparison.OrdinalIgnoreCase)) s = windows + "\\" + s;
        if (s.StartsWith(@"\??\")) s = s[4..];
        if (s.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) && s[0] != '"') return PathGuard.Normalize(s);
        return PathGuard.Normalize(CommandLine.Parse(s, File.Exists)?.File);
    }

    public static List<ServiceInfo> All()
    {
        var list = new List<ServiceInfo>();
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var n in root?.GetSubKeyNames() ?? [])
            try
            {
                using var k = root!.OpenSubKey(n);
                if (k?.GetValue("Type") is int type && CleanImagePath(k.GetValue("ImagePath") as string, win) is { } p)
                    list.Add(new(n, p, (type & 0x0B) != 0));
            }
            catch { }
        return list;
    }

    /// <summary>Why a path must stay because Windows loads a driver from it, or null.</summary>
    public static string? DriverInside(string path, IEnumerable<ServiceInfo>? services = null) =>
        PathGuard.Normalize(path) is { } n && (services ?? All()).FirstOrDefault(s => s.IsDriver && PathGuard.Within(s.Path, n)) is { } d
            ? $"Windows loads a driver from here ({d.Name})" : null;

    public static void Remove(string name)
    {
        if (name.Contains('"')) return;
        Shell.Run("sc.exe", $"stop \"{name}\"", 20);
        Thread.Sleep(800);
        Shell.Run("sc.exe", $"delete \"{name}\"", 20);
    }
}
