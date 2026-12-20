using System.Globalization;

namespace Voidsweep.Core;

public static class Format
{
    public static string Size(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double v = bytes;
        int u = -1;
        do { v /= 1024; u++; } while (v >= 999.5 && u < units.Length - 1);
        return v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[u];
    }

    public static string Count(long n, string one, string many) =>
        n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);

    public static string Ago(DateTime whenUtc, DateTime nowUtc)
    {
        var days = (nowUtc - whenUtc).TotalDays;
        if (days < 1) return "today";
        if (days < 2) return "yesterday";
        if (days < 60) return $"{(int)days} days ago";
        if (days < 730) return $"{(int)(days / 30.44)} months ago";
        return $"{(int)(days / 365.25)} years ago";
    }
}

public enum FileKind { Video, Pictures, Music, Archives, Programs, Documents, Other }

public static class FileKinds
{
    public const int Count = 7;
    static readonly Dictionary<string, FileKind> Map = Build();

    static Dictionary<string, FileKind> Build()
    {
        var m = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        void Add(FileKind k, string list) { foreach (var e in list.Split(' ')) m[e] = k; }
        Add(FileKind.Video, "mp4 mkv avi mov wmv webm m4v mpg mpeg ts m2ts flv vob 3gp");
        Add(FileKind.Pictures, "jpg jpeg png gif bmp tif tiff webp heic raw cr2 cr3 nef arw dng psd svg ico");
        Add(FileKind.Music, "mp3 flac wav aac ogg m4a wma opus aiff");
        Add(FileKind.Archives, "zip rar 7z tar gz bz2 xz zst iso img cab vsix vhd vhdx vmdk wim esd bak");
        Add(FileKind.Programs, "exe dll msi msix appx sys ocx so pak pck ucas utoc assets bundle jar pdb lib node winmd mui");
        Add(FileKind.Documents, "pdf doc docx xls xlsx ppt pptx txt md csv rtf odt epub html htm json xml one pst ost");
        return m;
    }

    static readonly Dictionary<string, FileKind>.AlternateLookup<ReadOnlySpan<char>> Lookup =
        Map.GetAlternateLookup<ReadOnlySpan<char>>();

    public static FileKind Of(ReadOnlySpan<char> name)
    {
        int dot = name.LastIndexOf('.');
        return dot >= 0 && Lookup.TryGetValue(name[(dot + 1)..], out var k) ? k : FileKind.Other;
    }
}

public readonly record struct Box(double X, double Y, double W, double H);

/// <summary>Squarified treemap: area follows size, tiles stay close to square.</summary>
public static class Treemap
{
    public static Box[] Layout(IReadOnlyList<long> sizesDescending, Box area)
    {
        var result = new Box[sizesDescending.Count];
        double total = 0;
        foreach (var s in sizesDescending) total += Math.Max(0, s);
        if (total <= 0 || area.W <= 0 || area.H <= 0) return result;
        double scale = area.W * area.H / total;
        double x = area.X, y = area.Y, w = area.W, h = area.H;
        int i = 0;
        while (i < result.Length)
        {
            double side = Math.Min(w, h);
            if (side <= 0) break;
            double sum = 0, best = double.MaxValue, max = 0;
            int end = i;
            while (end < result.Length)
            {
                double a = Math.Max(0, sizesDescending[end]) * scale;
                if (a <= 0) break;
                double s2 = sum + a;
                max = Math.Max(max, a);
                double worst = Math.Max(side * side * max / (s2 * s2), s2 * s2 / (side * side * a));
                if (worst > best) break;
                best = worst; sum = s2; end++;
            }
            if (end == i) break;
            double thick = sum / side, pos = 0;
            for (int k = i; k < end; k++)
            {
                double len = Math.Max(0, sizesDescending[k]) * scale / thick;
                result[k] = w >= h ? new Box(x, y + pos, thick, len) : new Box(x + pos, y, len, thick);
                pos += len;
            }
            if (w >= h) { x += thick; w -= thick; } else { y += thick; h -= thick; }
            i = end;
        }
        return result;
    }
}

public sealed record ParsedCommand(string File, string Arguments);

public static class CommandLine
{
    /// <summary>Splits an uninstall command, including unquoted paths that contain spaces.</summary>
    public static ParsedCommand? Parse(string? raw, Func<string, bool>? fileExists = null)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s[0] == '"')
        {
            int q = s.IndexOf('"', 1);
            return q < 2 ? null : new(s[1..q], s[(q + 1)..].Trim());
        }
        ParsedCommand? first = null;
        for (int at = 0; (at = s.IndexOf(".exe", at, StringComparison.OrdinalIgnoreCase)) >= 0;)
        {
            at += 4;
            if (at < s.Length && s[at] != ' ' && s[at] != ',') continue;
            var c = new ParsedCommand(s[..at], s[at..].TrimStart(',').Trim());
            first ??= c;
            if (fileExists?.Invoke(c.File) == true) return c;
        }
        if (first != null) return first;
        int sp = s.IndexOf(' ');
        return sp < 0 ? new(s, "") : new(s[..sp], s[(sp + 1)..].Trim());
    }

    public static string? MsiProductCode(string? text)
    {
        if (text == null) return null;
        int a = text.IndexOf('{'), b = a < 0 ? -1 : text.IndexOf('}', a);
        return b > a && Guid.TryParse(text[a..(b + 1)], out _) ? text[a..(b + 1)] : null;
    }

    /// <summary>The quietest command that is known to be right for this app.</summary>
    public static ParsedCommand? Uninstaller(string? quiet, string? normal, bool isMsi, string keyName, Func<string, bool>? exists = null)
    {
        var cmd = Parse(normal, exists);
        bool msi = isMsi || (cmd != null && cmd.File.Split('\\')[^1].StartsWith("msiexec", StringComparison.OrdinalIgnoreCase));
        if (msi && (MsiProductCode(normal) ?? MsiProductCode(keyName)) is { } code)
            return new("msiexec.exe", $"/x {code} /qn /norestart");
        if (Parse(quiet, exists) is { } q) return q;
        if (cmd == null) return null;
        var name = cmd.File.Split('\\')[^1];
        if (name.StartsWith("unins0", StringComparison.OrdinalIgnoreCase)
            && !cmd.Arguments.Contains("SILENT", StringComparison.OrdinalIgnoreCase))
            return cmd with { Arguments = (cmd.Arguments + " /VERYSILENT /SUPPRESSMSGBOXES /NORESTART").Trim() };
        return cmd;
    }
}
