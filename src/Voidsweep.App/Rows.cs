using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Voidsweep.Core;

namespace Voidsweep.App;

public abstract class Row : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh(string? name = null) => PropertyChanged?.Invoke(this, new(name ?? ""));
}

/// <summary>What the person has ticked. Also the one place that decides whether something may be ticked.</summary>
public sealed class Selection(Func<string, string?> whyBlocked)
{
    readonly HashSet<Node> _nodes = [];
    readonly HashSet<InstalledApp> _apps = [];
    readonly Dictionary<Node, string?> _blocked = [];
    public event Action? Changed;
    public IReadOnlyCollection<Node> Nodes => _nodes;
    public IReadOnlyCollection<InstalledApp> Apps => _apps;
    public string? Blocked(Node n) => _blocked.TryGetValue(n, out var b) ? b : _blocked[n] = whyBlocked(n.FullPath);
    public bool Has(Node n) { for (Node? p = n; p != null; p = p.Parent) if (_nodes.Contains(p)) return true; return false; }
    public bool Has(InstalledApp a) => _apps.Contains(a);
    public void Set(Node n, bool on)
    {
        if (on && Blocked(n) == null && !Has(n))
        {
            _nodes.RemoveWhere(x => { for (var p = x.Parent; p != null; p = p.Parent) if (p == n) return true; return false; });
            _nodes.Add(n);
        }
        else if (!on) _nodes.Remove(n);
        Changed?.Invoke();
    }
    public void Set(InstalledApp a, bool on) { if (on && a.Blocked == null) _apps.Add(a); else _apps.Remove(a); Changed?.Invoke(); }
    public void Clear() { _nodes.Clear(); _apps.Clear(); Changed?.Invoke(); }
    public void Forget() { _blocked.Clear(); Clear(); }
    public int Count => _nodes.Count + _apps.Count;
    public long Size => _nodes.Sum(n => n.Size) + _apps.Sum(a => a.Size);
}

public sealed class NodeRow(Node node, long biggest, Selection sel) : Row
{
    public Node Node => node;
    public string Name => node.Name.TrimEnd('\\');
    public string SizeText => Format.Size(node.Size);
    public double Bar => biggest > 0 ? Math.Max(2, 190.0 * node.Size / biggest) : 0;
    public Brush Tone => Theme.B(Theme.Of(node.Kind));
    public string KindText => Theme.NameOf(node.Kind);
    public Visibility FolderOnly => node.IsFolder ? Visibility.Visible : Visibility.Hidden;
    public string Folder => Path.GetDirectoryName(node.FullPath) ?? "";
    public string Changed => "Changed " + Format.Ago(node.Changed, DateTime.UtcNow);
    public string Tip => sel.Blocked(node) is { } b ? b + "." : node.FullPath;
    // A ticked folder covers everything in it, so its contents show as ticked and locked in.
    public bool CanChoose => sel.Blocked(node) == null && (node.Parent == null || !sel.Has(node.Parent));
    public bool Chosen { get => sel.Has(node); set => sel.Set(node, value); }
}

public sealed class AppRow(InstalledApp app, Selection sel) : Row
{
    public InstalledApp App => app;
    public string Name => app.Name;
    public string Publisher => app.Publisher;
    public string Why => app.Why;
    public string Where => app.Folder ?? "Folder unknown";
    public string SizeText => app.Size > 0 ? Format.Size(app.Size) : "Unknown";
    public string VerdictText => Label(app.Verdict);
    public Brush Tone => Theme.B(app.Verdict switch { Verdict.LikelyUnused => Theme.Solar, Verdict.InUse => Theme.Ion, _ => Theme.Dim });
    public bool CanChoose => app.Blocked == null;
    public bool Chosen { get => sel.Has(app); set => sel.Set(app, value); }
    public static string Label(Verdict v) => v switch { Verdict.LikelyUnused => "Likely unused", Verdict.InUse => "In use", _ => "Not sure" };
}

public sealed class ReviewRow : Row
{
    public RemovalPlan? Plan { get; init; }
    public RemovalPart? Part { get; init; }
    public Node? Node { get; init; }
    public ReviewRow? Owner { get; init; }
    public required string Title { get; init; }
    public string Detail { get; init; } = "";
    public string Note { get; init; } = "";
    public Action? Edited { get; set; }
    bool _chosen = true;
    public bool Chosen
    {
        get => Part != null ? Part.Chosen && Owner!.Chosen : _chosen;
        set { if (Part != null) { if (Owner!.Chosen) Part.Chosen = value; } else _chosen = value; Edited?.Invoke(); }
    }
    public long Size => Node?.Size ?? Part?.Size ?? Plan?.Size ?? 0;
    public string SizeText => Size > 0 ? Format.Size(Size) : "";
    public Thickness Indent => new(Part != null ? 34 : 0, 0, 0, 0);
    public FontWeight Weight => Part != null ? FontWeights.Normal : FontWeights.SemiBold;
    public Visibility HasNote => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasDetail => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}
