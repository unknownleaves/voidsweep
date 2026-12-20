namespace Voidsweep.Core;

/// <summary>Decides what may never be deleted. Works on text, so every rule is testable anywhere.</summary>
public sealed class PathGuard
{
    readonly List<string> _subtrees = [];   // the folder and everything in it
    readonly List<string> _containers = []; // the folder itself, not its contents
    readonly string _users;
    readonly Func<string, string> _canonical;

    static readonly string[] RootNames =
    [
        "Windows", "Boot", "EFI", "Recovery", "System Volume Information", "$Recycle.Bin", "$WinREAgent", "$SysReset",
        "bootmgr", "BOOTNXT", "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp", "DumpStack.log",
        "Config.Msi", "Documents and Settings", "MSOCache", "WindowsApps", "WpSystem", "WUDownloadCache",
    ];
    static readonly string[] RootContainers = ["Program Files", "Program Files (x86)", "ProgramData", "Users"];

    public PathGuard(IEnumerable<string> protectedTrees, IEnumerable<string> containers, string usersFolder,
        Func<string, string>? canonical = null)
    {
        _canonical = canonical ?? (p => p);
        _users = Normalize(usersFolder) ?? @"C:\Users";
        foreach (var p in protectedTrees) if (Normalize(p) is { } n) _subtrees.Add(n);
        foreach (var p in containers) if (Normalize(p) is { } n) _containers.Add(n);
    }

    public const string InsideOnly = "This folder is part of how Windows is organised. You can delete items inside it";

    /// <summary>A plain X:\a\b path, or null when it is not one (network share, stream, relative path).</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim().Replace('/', '\\');
        if (p.StartsWith(@"\\?\") || p.StartsWith(@"\\.\") || p.StartsWith(@"\??\")) p = p[4..];
        if (p.Length < 2 || !char.IsAsciiLetter(p[0]) || p[1] != ':') return null;
        if (p.Length > 2 && p[2] != '\\') return null;
        var parts = new List<string>();
        foreach (var raw in p[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw == ".") continue;
            if (raw == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            var part = raw.TrimEnd('.', ' ');
            if (part.Length == 0 || part.AsSpan().IndexOfAny(":*?\"<>|") >= 0) return null;
            parts.Add(part);
        }
        return char.ToUpperInvariant(p[0]) + @":\" + string.Join('\\', parts);
    }

    public static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or lies inside it.</summary>
    public static bool Within(string path, string root)
    {
        root = root.TrimEnd('\\');
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && (path.Length == root.Length || path[root.Length] == '\\');
    }

    /// <summary>Null when deletion is allowed, otherwise the reason it is not.</summary>
    public string? WhyBlocked(string path)
    {
        if (Normalize(path) is not { } n) return "Voidsweep only deletes from drives on this PC";
        // Windows drops a trailing dot or space, so such a name could resolve to a different item.
        if (path.Trim().TrimEnd('\\', '/').Split('\\', '/').Any(x => x.Length > 0 && x is not ("." or "..") && x[^1] is '.' or ' '))
            return Check(n) ?? "This has an unusual name that Windows could confuse with another item";
        if (Check(n) is { } r) return r;
        string real;
        try { real = _canonical(n); } catch { return "Windows would not confirm where this really is"; }
        if (Normalize(real) is not { } c) return "This leads somewhere Voidsweep does not delete from";
        return Same(c, n) ? null : Check(c);
    }

    public bool IsAllowed(string path) => WhyBlocked(path) == null;

    string? Check(string n)
    {
        if (n.Length <= 3) return "This is a whole drive";
        var top = n[3..].Split('\\');
        foreach (var r in RootNames) if (Same(top[0], r)) return "Windows needs this";
        if (top.Length == 1)
            foreach (var r in RootContainers) if (Same(top[0], r)) return InsideOnly;
        foreach (var t in _subtrees)
        {
            if (Within(n, t)) return "Windows needs this";
            if (Within(t, n)) return "This contains files Windows needs";
        }
        foreach (var c in _containers)
            if (Within(c, n)) return InsideOnly;
        if (Within(n, _users) && !n.AsSpan(_users.Length).TrimStart('\\').Contains('\\'))
            return "This is a user account's folder";
        return null;
    }

    public static PathGuard ForThisPc(string ownFolder)
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var win = F(Environment.SpecialFolder.Windows);
        var pd = F(Environment.SpecialFolder.CommonApplicationData);
        var profile = F(Environment.SpecialFolder.UserProfile);
        var pfs = new[] { F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86) };
        var trees = new List<string> { win, ownFolder, Path.Combine(pd, "Microsoft"), Path.Combine(pd, "Package Cache"), Path.Combine(pd, "Packages") };
        foreach (var pf in pfs.Where(p => p.Length > 0))
        {
            foreach (var d in new[] { "WindowsApps", "Windows Defender", "Windows Defender Advanced Threat Protection", "Windows NT",
                "Windows Mail", "Windows Media Player", "Windows Photo Viewer", "Windows Security", "Windows Sidebar", "WindowsPowerShell",
                "ModifiableWindowsApps", "Internet Explorer", "Reference Assemblies", @"Common Files\Microsoft Shared",
                @"Common Files\System", @"Common Files\Services", @"Microsoft\EdgeWebView", @"Microsoft\EdgeUpdate", @"Microsoft\EdgeCore" })
                trees.Add(Path.Combine(pf, d));
        }
        var local = F(Environment.SpecialFolder.LocalApplicationData);
        trees.Add(Path.Combine(local, "Microsoft", "Windows"));
        trees.Add(Path.Combine(local, "Packages"));
        trees.Add(Path.Combine(F(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows"));
        var boxes = new List<string>
        {
            pd, profile, local, F(Environment.SpecialFolder.ApplicationData), Path.Combine(profile, "AppData", "LocalLow"),
            Path.Combine(local, "Programs"), Path.Combine(local, "Temp"), Path.Combine(profile, "Downloads"),
            F(Environment.SpecialFolder.Desktop), F(Environment.SpecialFolder.MyDocuments), F(Environment.SpecialFolder.MyPictures),
            F(Environment.SpecialFolder.MyMusic), F(Environment.SpecialFolder.MyVideos),
            F(Environment.SpecialFolder.CommonDesktopDirectory), F(Environment.SpecialFolder.CommonDocuments),
            Environment.GetEnvironmentVariable("OneDrive") ?? "",
        };
        boxes.AddRange(pfs);
        boxes.AddRange(pfs.Where(p => p.Length > 0).Select(p => Path.Combine(p, "Common Files")));
        return new PathGuard(trees, boxes, Path.GetDirectoryName(profile) ?? @"C:\Users", WindowsPaths.Canonical);
    }
}
