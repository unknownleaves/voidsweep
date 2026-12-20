using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace Voidsweep.Core;

public sealed class Node
{
    public required string Name { get; init; }
    public Node? Parent { get; internal set; }
    public bool IsFolder { get; init; }
    public long Size { get; internal set; }
    public long Files { get; internal set; }
    public DateTime Changed { get; internal set; }
    public FileKind Kind { get; internal set; }
    /// <summary>Folders plus files large enough to list on their own, biggest first.</summary>
    public List<Node> Children { get; internal set; } = None;
    public long SmallSize { get; internal set; }
    public long SmallFiles { get; internal set; }
    internal long[]? ByKind;
    static readonly List<Node> None = [];

    public string FullPath
    {
        get
        {
            var parts = new Stack<string>();
            for (var n = this; n != null; n = n.Parent) parts.Push(n.Name);
            var root = parts.Pop();
            return parts.Count == 0 ? root : Path.Combine(root, string.Join(Path.DirectorySeparatorChar, parts));
        }
    }

    /// <summary>Takes a deleted item out of the totals all the way up.</summary>
    public void Remove()
    {
        if (Parent == null) return;
        Parent.Children.Remove(this);
        for (var p = Parent; p != null; p = p.Parent) { p.Size -= Size; p.Files -= Files; }
        Parent = null;
    }
}

public sealed class ScanProgress
{
    internal long _files, _bytes, _denied;
    public long Files => Interlocked.Read(ref _files);
    public long Bytes => Interlocked.Read(ref _bytes);
    public long Denied => Interlocked.Read(ref _denied);
    public volatile string Current = "";
}

public static class Scanner
{
    public static long TSize, NSize, TLink, NLink, TRead, NDir; public static bool NoSize;
    public const long ListedFileSize = 1 << 20;
    const FileAttributes CloudOnly = (FileAttributes)(0x1000 | 0x40000 | 0x400000);
    readonly record struct Entry(string? Name, bool Folder, bool Reparse, long Size, DateTime Changed, FileKind Kind, FileAttributes Attr);

    /// <summary>Space a file takes on this drive. Files that live only in the cloud take none.</summary>
    public static long LocalSize(long length, FileAttributes a) => (a & CloudOnly) != 0 ? 0 : length;

    public static Task<Node> ScanAsync(string root, ScanProgress progress, CancellationToken ct) => Task.Run(() =>
    {
        var top = new Node { Name = root, IsFolder = true };
        var work = new BlockingCollection<(Node, string)>(new ConcurrentStack<(Node, string)>());
        int pending = 1;
        work.Add((top, root));
        var threads = new Thread[Math.Clamp(Environment.ProcessorCount, 2, 12)];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                foreach (var (node, path) in work.GetConsumingEnumerable())
                {
                    if (!ct.IsCancellationRequested)
                        try { long q = System.Diagnostics.Stopwatch.GetTimestamp(); ReadFolder(node, path); Interlocked.Add(ref TRead, System.Diagnostics.Stopwatch.GetTimestamp() - q); Interlocked.Increment(ref NDir); } catch (Exception) { Interlocked.Increment(ref progress._denied); }
                    if (Interlocked.Decrement(ref pending) == 0) work.CompleteAdding();
                }
            }) { IsBackground = true };
            threads[i].Start();
        }
        foreach (var t in threads) t.Join();
        ct.ThrowIfCancellationRequested();
        Total(top);
        return top;

        void ReadFolder(Node node, string path)
        {
            progress.Current = path;
            var kids = new List<Node>();
            var kinds = new long[FileKinds.Count];
            long files = 0, bytes = 0;
            try
            {
                var items = new FileSystemEnumerable<Entry>(path, (ref FileSystemEntry e) =>
                {
                    var a = e.Attributes;
                    bool reparse = (a & FileAttributes.ReparsePoint) != 0;
                    if (e.IsDirectory) return new(e.FileName.ToString(), true, reparse, 0, default, FileKind.Other, a);
                    long size = LocalSize(e.Length, a);
                    bool odd = (a & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0;
                    return new(size >= ListedFileSize || odd || reparse ? e.FileName.ToString() : null, false, reparse, size,
                        size >= ListedFileSize ? e.LastWriteTimeUtc.UtcDateTime : default, FileKinds.Of(e.FileName), a);
                }, new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, BufferSize = 65536 });

                foreach (var e in items)
                {
                    if (e.Folder)
                    {
                        var full = Path.Combine(path, e.Name!);
                        // A link's contents belong to wherever it points, so they are not counted here.
                        if (e.Reparse) Interlocked.Increment(ref NLink); if (e.Reparse && IsLink(full, true)) continue;
                        var child = new Node { Name = e.Name!, IsFolder = true, Parent = node };
                        kids.Add(child);
                        Interlocked.Increment(ref pending);
                        work.Add((child, full));
                        continue;
                    }
                    long size = e.Size;
                    if (e.Reparse && size > 0 && IsLink(Path.Combine(path, e.Name!), false)) size = 0;
                    if (size > 0 && OperatingSystem.IsWindows() && (e.Attr & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0)
                        { if (!NoSize) { long q = System.Diagnostics.Stopwatch.GetTimestamp(); size = WindowsPaths.SizeOnDisk(Path.Combine(path, e.Name!), size); Interlocked.Add(ref TSize, System.Diagnostics.Stopwatch.GetTimestamp() - q); } Interlocked.Increment(ref NSize); }
                    files++; bytes += size; kinds[(int)e.Kind] += size;
                    if (size >= ListedFileSize)
                        kids.Add(new Node { Name = e.Name!, Parent = node, Size = size, Files = 1, Changed = e.Changed, Kind = e.Kind });
                    else { node.SmallFiles++; node.SmallSize += size; }
                }
            }
            finally
            {
                node.Children = kids; node.ByKind = kinds;
                Interlocked.Add(ref progress._files, files);
                Interlocked.Add(ref progress._bytes, bytes);
            }
        }
    }, ct);

    internal static bool IsLink(string path, bool folder)
    {
        try { return (folder ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path)).LinkTarget != null; }
        catch { return true; }
    }

    static void Total(Node n)
    {
        n.Size = n.SmallSize; n.Files = n.SmallFiles;
        var kinds = n.ByKind ?? new long[FileKinds.Count];
        foreach (var c in n.Children)
        {
            if (c.IsFolder)
            {
                Total(c);
                for (int i = 0; i < kinds.Length; i++) kinds[i] += c.ByKind![i];
                if (c != n) c.ByKind = null;
            }
            n.Size += c.Size; n.Files += c.Files;
        }
        n.ByKind = kinds;
        int best = (int)FileKind.Other;
        for (int i = 0; i < kinds.Length; i++) if (kinds[i] > kinds[best]) best = i;
        n.Kind = (FileKind)best;
        n.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        n.Children.TrimExcess();
    }

    public static List<Node> Largest(IEnumerable<Node> roots, int count)
    {
        var heap = new PriorityQueue<Node, long>();
        var stack = new Stack<Node>(roots);
        while (stack.TryPop(out var n))
            foreach (var c in n.Children)
                if (c.IsFolder) stack.Push(c);
                else if (heap.Count < count) heap.Enqueue(c, c.Size);
                else heap.EnqueueDequeue(c, c.Size);
        var list = new List<Node>(heap.Count);
        while (heap.TryDequeue(out var n, out _)) list.Add(n);
        list.Reverse();
        return list;
    }

    /// <summary>Quick total for one folder, without building a tree.</summary>
    public static long Measure(string folder, CancellationToken ct = default)
    {
        long total = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var e = new FileSystemEnumerable<long>(folder, (ref FileSystemEntry x) => LocalSize(x.Length, x.Attributes), opts)
            {
                ShouldIncludePredicate = (ref FileSystemEntry x) => !x.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry x) => (x.Attributes & FileAttributes.ReparsePoint) == 0,
            };
            foreach (var s in e) { total += s; if (ct.IsCancellationRequested) break; }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return total;
    }
}
