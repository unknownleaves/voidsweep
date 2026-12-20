namespace Voidsweep.Core;

public interface ILockBreaker
{
    /// <summary>Closes programs holding this file. True if something was closed.</summary>
    bool Release(string path);
    bool TakeOwnership(string path, bool folder);
    bool DeleteAtRestart(string path);
}

public sealed class DeleteReport
{
    public long Freed;
    public int Deleted;
    public long AtRestartBytes;
    public List<string> AtRestart { get; } = [];
    public List<(string Path, string Why)> Failed { get; } = [];
    public bool Complete => Failed.Count == 0;
    public void Add(DeleteReport o)
    {
        Freed += o.Freed; Deleted += o.Deleted; AtRestartBytes += o.AtRestartBytes;
        AtRestart.AddRange(o.AtRestart); Failed.AddRange(o.Failed);
    }
}

public sealed class ForceDeleter(Func<string, string?> whyBlocked, ILockBreaker? breaker)
{
    public DeleteReport Delete(string path, Action<string, long>? progress = null, CancellationToken ct = default)
    {
        var report = new DeleteReport();
        // Checked again here, so nothing reaches the disk on the strength of an earlier check.
        if (whyBlocked(path) is { } why) { report.Failed.Add((path, why)); return report; }
        Remove(path, report, progress, ct);
        return report;
    }

    enum Outcome { Gone, Later, Stays }

    Outcome Remove(string path, DeleteReport r, Action<string, long>? progress, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) { r.Failed.Add((path, "You stopped before this was deleted")); return Outcome.Stays; }
        FileAttributes attr;
        try { attr = File.GetAttributes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Outcome.Gone; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            breaker?.TakeOwnership(path, Directory.Exists(path));
            try { attr = File.GetAttributes(path); } catch { r.Failed.Add((path, e.Message)); return Outcome.Stays; }
        }
        bool folder = (attr & FileAttributes.Directory) != 0;
        bool link = (attr & FileAttributes.ReparsePoint) != 0 && Scanner.IsLink(path, folder);
        bool later = false;

        if (folder && !link)
        {
            string[] inside;
            try { inside = Directory.GetFileSystemEntries(path, "*", All); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                breaker?.TakeOwnership(path, true);
                try { inside = Directory.GetFileSystemEntries(path, "*", All); }
                catch (Exception e2) { r.Failed.Add((path, e2.Message)); return Outcome.Stays; }
            }
            bool stays = false;
            foreach (var p in inside)
            {
                var o = Remove(p, r, progress, ct);
                stays |= o == Outcome.Stays;
                later |= o == Outcome.Later;
            }
            if (stays) return Outcome.Stays; // the item inside is already reported
        }

        long size = 0;
        if (!folder && !link) try { size = Scanner.LocalSize(new FileInfo(path).Length, attr); } catch { }
        Exception? last = null;
        if (!later)
            for (int step = 0; step < 4; step++)
            {
                try
                {
                    if (!link && (attr & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
                        File.SetAttributes(path, folder ? FileAttributes.Directory : FileAttributes.Normal);
                    if (folder) Directory.Delete(path, false); else File.Delete(path);
                    if (!folder) { r.Deleted++; r.Freed += size; }
                    progress?.Invoke(path, size);
                    return Outcome.Gone;
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Outcome.Gone; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    last = e;
                    if (breaker == null) break;
                    if (step == 0 && !folder) breaker.Release(path);
                    else if (step <= 1) breaker.TakeOwnership(path, folder);
                    else Thread.Sleep(150);
                }
            }
        if (breaker?.DeleteAtRestart(path) == true)
        {
            r.AtRestart.Add(path); r.AtRestartBytes += size;
            return Outcome.Later;
        }
        r.Failed.Add((path, last?.Message ?? "Windows would not delete this"));
        return Outcome.Stays;
    }

    static readonly EnumerationOptions All = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
}
