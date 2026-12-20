using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Voidsweep.Core;

namespace Voidsweep.App;

public partial class MainWindow
{
    List<ReviewRow> _review = [];
    CancellationTokenSource? _stop, _skip;

    void ShowBox(FrameworkElement? box)
    {
        Overlay.Visibility = box == null ? Visibility.Collapsed : Visibility.Visible;
        Body.IsEnabled = Tray.IsEnabled = box == null; // keeps the keyboard inside the dialog
        foreach (var b in new FrameworkElement[] { ReviewBox, WorkBox, DoneBox }) b.Visibility = b == box ? Visibility.Visible : Visibility.Collapsed;
        if (box != null) Overlay.Focus();
    }

    async void ReviewClick(object s, RoutedEventArgs e) => await Review();

    async Task Review()
    {
        var apps = _sel.Apps.OrderByDescending(a => a.Size).ToList();
        Tray.IsEnabled = false;
        List<RemovalPlan> plans;
        try { plans = await Task.Run(() => apps.Select(a => _remover.Plan(a, _apps)).ToList()); } finally { Tray.IsEnabled = true; }
        _review = [];
        foreach (var p in plans)
        {
            var head = new ReviewRow { Plan = p, Title = p.App.Name, Note = p.Warning };
            _review.Add(head);
            foreach (var part in p.Parts)
                _review.Add(new ReviewRow { Part = part, Owner = head, Title = part.Label, Detail = part.Kind == PartKind.Service ? $"{part.Extra}, {part.Path}" : part.Path, Note = part.Note });
        }
        foreach (var n in _sel.Nodes.OrderByDescending(n => n.Size))
            _review.Add(new ReviewRow { Node = n, Title = n.Name, Detail = n.FullPath + (n.IsFolder ? $" ({Format.Count(n.Files, "file", "files")})" : "") });
        foreach (var r in _review) r.Edited = ReviewEdited;
        ReviewList.ItemsSource = _review;
        SureBox.IsChecked = false;
        ReviewEdited();
        ShowBox(ReviewBox);
    }

    IEnumerable<ReviewRow> Chosen => _review.Where(r => r.Part == null && r.Chosen);
    void ReviewEdited()
    {
        // Agreement covers the list as it stood, so any change asks for it again.
        SureBox.IsChecked = false;
        foreach (var r in _review) r.Refresh();
        long size = Chosen.Sum(r => r.Size); int n = Chosen.Count();
        ReviewTitle.Text = $"Force delete {Format.Count(n, "item", "items")}";
        DeleteBtn.Content = size > 0 ? $"Force delete {Format.Size(size)}" : "Force delete";
        SureChanged(this, new());
    }
    void SureChanged(object s, RoutedEventArgs e) { if (DeleteBtn != null) DeleteBtn.IsEnabled = SureBox.IsChecked == true && Chosen.Any(); }
    void CancelReview(object s, RoutedEventArgs e) => ShowBox(null);
    async void DeleteClick(object s, RoutedEventArgs e) => await DeleteChosen();
    void SkipClick(object s, RoutedEventArgs e) { _skip?.Cancel(); SkipBtn.Visibility = Visibility.Collapsed; }
    void StopClick(object s, RoutedEventArgs e) { _stop?.Cancel(); StopBtn.IsEnabled = false; WorkText.Text = "Stopping after this step"; }

    async Task DeleteChosen()
    {
        var work = Chosen.ToList();
        long total = Math.Max(1, work.Sum(r => r.Size)), done = 0;
        _stop = new(); var ct = _stop.Token;
        string now = ""; StopBtn.IsEnabled = true; SkipBtn.Visibility = Visibility.Collapsed;
        WorkTitle.Text = "Deleting"; WorkBar.Width = 0;
        ShowBox(WorkBox);
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        clock.Tick += (_, _) =>
        {
            if (ct.IsCancellationRequested) return;
            WorkText.Text = now; WorkBar.Width = WorkBox.Width * Math.Min(1, (double)Interlocked.Read(ref done) / total);
            SkipBtn.Visibility = now.StartsWith("Running the uninstaller") && _skip is { IsCancellationRequested: false } ? Visibility.Visible : Visibility.Collapsed;
        };
        clock.Start();
        var report = new DeleteReport();
        void Step(string what, long bytes) { now = what; Interlocked.Add(ref done, bytes); }
        var removed = new List<InstalledApp>();
        try
        {
            foreach (var r in work)
            {
                if (ct.IsCancellationRequested) { report.Failed.Add((r.Title, "You stopped before this was deleted")); continue; }
                _skip = new();
                var skip = _skip.Token;
                try
                {
                    var one = await Task.Run(() => r.Plan != null ? _remover.Execute(r.Plan, Step, skip, ct) : _force.Delete(r.Node!.FullPath, Step, ct));
                    report.Add(one);
                    if (one.Complete && r.Plan != null) removed.Add(r.Plan.App);
                    App.Log($"Delete {r.Title} [{r.Node?.FullPath ?? r.Plan?.App.Folder}]: freed {one.Freed}, restart {one.AtRestart.Count}, failed {one.Failed.Count}");
                }
                catch (Exception x) { report.Failed.Add((r.Title, x.Message)); App.Log("Error: " + x); }
            }
        }
        finally { clock.Stop(); _stop.Dispose(); _stop = null; _skip = null; }
        Update(work, removed);
        ShowResult(report);
    }

    Node? Find(string path)
    {
        foreach (var root in _roots)
        {
            if (!PathGuard.Within(path, root.Name)) continue;
            Node? n = root;
            foreach (var part in path[root.Name.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                if ((n = n?.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase))) == null) break;
            return n;
        }
        return null;
    }

    void Update(List<ReviewRow> work, List<InstalledApp> removed)
    {
        static bool Gone(string p) => !Directory.Exists(p) && !File.Exists(p);
        var nodes = work.Where(r => r.Node != null).Select(r => r.Node!).ToList();
        foreach (var r in work.Where(r => r.Plan != null))
            foreach (var p in r.Plan!.Parts.Where(p => p.Kind is PartKind.Folder or PartKind.Data && p.Chosen)) if (Find(p.Path) is { } n) nodes.Add(n);
        foreach (var n in nodes) if (n.Parent != null && Gone(n.FullPath)) n.Remove();
        _apps = _apps.Except(removed).ToList();
        // Whatever could not be deleted leaves the selection too, so a second attempt is a fresh choice.
        _sel.Forget();
        while (_at?.Parent is { } up && Gone(_at.FullPath)) _at = up;
        GoTo(_at); ShowFiles(); ShowVerdictChips(); ShowApps(); LoadDrives();
    }

    void ShowResult(DeleteReport r)
    {
        bool later = r.AtRestart.Count > 0;
        DoneTitle.Text = r.Freed > 0 ? $"{Format.Size(r.Freed)} freed" : later ? "Waiting for a restart" : r.Complete ? "Deleted" : "Nothing was deleted";
        var lines = new List<string>();
        if (later) lines.Add($"{Format.Count(r.AtRestart.Count, "item is", "items are")} locked by Windows and will be deleted when you restart. Restart before reinstalling anything to the same folder.");
        if (!r.Complete) lines.Add($"{Format.Count(r.Failed.Count, "item was", "items were")} not deleted:");
        if (lines.Count == 0) lines.Add("Everything you chose is gone.");
        DoneText.Text = string.Join("\n", lines);
        DoneList.Items.Clear();
        foreach (var (p, why) in r.Failed.Take(200))
        {
            var box = new StackPanel();
            box.Children.Add(new TextBlock { Text = p, ToolTip = p });
            box.Children.Add(new TextBlock { Text = why, Foreground = Theme.B(Theme.Solar), FontSize = 13, TextWrapping = TextWrapping.Wrap });
            DoneList.Items.Add(box);
        }
        DoneList.Visibility = r.Complete ? Visibility.Collapsed : Visibility.Visible;
        ShowBox(DoneBox); DoneBtn.Focus();
    }
    void DoneClick(object s, RoutedEventArgs e) => ShowBox(null);
}
