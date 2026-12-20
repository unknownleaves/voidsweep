using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Voidsweep.Core;

namespace Voidsweep.App;

public partial class MainWindow : Window
{
    readonly PathGuard _guard;
    readonly Selection _sel;
    readonly ForceDeleter _force;
    readonly AppRemover _remover;
    List<ServiceInfo> _services = [];
    List<Node> _roots = [];
    List<InstalledApp> _apps = [];
    Node? _at;
    CancellationTokenSource? _scan;
    Verdict? _show = Verdict.LikelyUnused;
    int _days = 90;
    string[] _scanned = [];
    readonly DispatcherTimer _toast = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow()
    {
        _guard = PathGuard.ForThisPc(AppContext.BaseDirectory);
        _sel = new Selection(p => _guard.WhyBlocked(p) ?? Services.DriverInside(p, _services));
        _force = new ForceDeleter(p => _guard.WhyBlocked(p) ?? Services.DriverInside(p), new WindowsLockBreaker());
        _remover = new AppRemover(_guard, _force);
        InitializeComponent();
        _services = Services.All();
        _toast.Tick += (_, _) => { _toast.Stop(); Toast.Visibility = Visibility.Collapsed; };
        _sel.Changed += SelectionChanged;
        Map.IsChosen = _sel.Has; Map.IsSystem = n => n.Parent != null && _sel.Blocked(n) is { } why && why != PathGuard.InsideOnly;
        Map.Open += GoTo; Map.Toggle += n => Choose(n);
        Map.Hover += n => MapHint.Text = n == null ? "" : _sel.Blocked(n) is { } b ? b : $"{n.Name.TrimEnd('\\')}, {Format.Size(n.Size)}, {Format.Count(n.Files, "file", "files")}";
        foreach (var k in Enum.GetValues<FileKind>())
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 18, 4) };
            p.Children.Add(new System.Windows.Shapes.Rectangle { Width = 11, Height = 11, Fill = Theme.B(Theme.Of(k)), Margin = new(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(new TextBlock { Text = Theme.NameOf(k), FontSize = 13, Foreground = Theme.B(Theme.Dim) });
            Legend.Children.Add(p);
        }
        Chips(DayChips, "days", [("30 days", 30), ("90 days", 90), ("6 months", 182), ("1 year", 365)], _days, async d => { _days = d; await JudgeApps(); });
        ShowVerdictChips();
        LoadDrives();
        StateChanged += (_, _) => RootGrid.Margin = WindowState == WindowState.Maximized ? new(7) : new(0);
        Closing += (_, e) => { if (_stop != null) { e.Cancel = true; Say("Voidsweep is still deleting. Stop it first."); } };
    }

    void Chips<T>(Panel panel, string group, (string Text, T Value)[] items, T current, Action<T> pick)
    {
        panel.Children.Clear();
        foreach (var (text, value) in items)
        {
            var b = new RadioButton { Style = (Style)FindResource("Chip"), Content = text, GroupName = group, IsChecked = Equals(value, current) };
            b.Click += (_, _) => pick(value);
            panel.Children.Add(b);
        }
    }

    void Say(string text) { ToastText.Text = text; Toast.Visibility = Visibility.Visible; _toast.Stop(); _toast.Start(); }

    // ---------- drives and scanning ----------
    IEnumerable<DriveRing> AllRings => Rings.Children.OfType<DriveRing>();

    void LoadDrives()
    {
        var chosen = AllRings.Where(r => r.IsChecked == true).Select(r => r.Root).ToHashSet();
        Rings.Children.Clear();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady || d.TotalSize <= 0) continue;
                var ring = new DriveRing
                {
                    Root = d.Name, IsChecked = chosen.Contains(d.Name),
                    Label = d.VolumeLabel is { Length: > 0 } v ? v : d.DriveType == DriveType.Removable ? "USB drive" : d.Name == Path.GetPathRoot(Environment.SystemDirectory) ? "Windows" : "Drive",
                };
                ring.SetSpace(d.TotalSize, d.TotalFreeSpace);
                ring.Click += (_, _) => DrivesPicked();
                Rings.Children.Add(ring);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        DrivesPicked();
    }

    void DrivesPicked()
    {
        int n = AllRings.Count(r => r.IsChecked == true);
        if (_scan != null) return;
        ScanBtn.Content = n == 0 ? "Scan" : n == 1 ? "Scan 1 drive" : $"Scan {n} drives";
        ScanBtn.IsEnabled = n > 0;
        ScanText.Text = n == 0 ? "Select at least one drive" : "";
    }

    async void ScanClick(object s, RoutedEventArgs e) { if (_scan != null) _scan.Cancel(); else await Scan(); }

    async Task Scan()
    {
        var rings = AllRings.Where(r => r.IsChecked == true).ToList();
        if (rings.Count == 0) return;
        var cts = _scan = new CancellationTokenSource();
        _sel.Forget();
        ScanBtn.Content = "Stop scanning"; ScanBtn.Style = (Style)FindResource("Quiet");
        DrivesTitle.Text = rings.Count == 1 ? "Scanning your drive" : "Scanning your drives";
        NavMap.IsEnabled = NavFiles.IsEnabled = NavApps.IsEnabled = false;
        var progress = rings.Select(_ => new ScanProgress()).ToList();
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        var finished = new bool[rings.Count];
        clock.Tick += (_, _) =>
        {
            for (int i = 0; i < rings.Count; i++) rings[i].SetScan(finished[i] ? -1 : rings[i].Used > 0 ? (double)progress[i].Bytes / rings[i].Used : 0);
            ScanText.Text = finished.All(f => f) ? "Checking when your apps were last opened" : $"{Format.Count(progress.Sum(p => p.Files), "file", "files")}   {progress.First(p => !finished[progress.IndexOf(p)]).Current}";
        };
        foreach (var r in rings) r.SetScan(0);
        clock.Start();
        try
        {
            var timer = Stopwatch.StartNew(); double scanned = 0;
            var appsTask = Task.Run(() => AppCatalog.Read(_guard));
            var roots = await Task.WhenAll(rings.Select(async (r, i) => { var n = await Scanner.ScanAsync(r.Root, progress[i], cts.Token); finished[i] = true; return n; }));
            scanned = timer.Elapsed.TotalSeconds;
            var apps = await appsTask;
            _roots = [.. roots]; _apps = apps;
            await Task.Run(() => AppCatalog.Inspect(apps, _days, cts.Token, f => Find(f)?.Size)); _scanned = [.. rings.Select(r => r.Root[..2].ToUpperInvariant())];
            _services = Services.All();
            NavMap.IsEnabled = NavFiles.IsEnabled = NavApps.IsEnabled = true;
            long denied = progress.Sum(p => p.Denied);
            DrivesNote.Text = denied == 0 ? "Scan complete." : $"Scan complete. Windows kept {Format.Count(denied, "folder", "folders")} private, so their sizes are not included.";
            App.Log($"Scanned {string.Join(", ", _scanned)}: {roots.Sum(r => r.Files)} files, {denied} folders denied, {apps.Count} apps. Files {scanned:0.0}s, everything {timer.Elapsed.TotalSeconds:0.0}s");
            ShowVerdictChips(); ShowApps(); ShowFiles(); GoTo(_roots.Count == 1 ? _roots[0] : null);
            NavMap.IsChecked = true;
        }
        catch (OperationCanceledException) { Say("Scan stopped"); NavMap.IsEnabled = NavFiles.IsEnabled = NavApps.IsEnabled = _roots.Count > 0; }
        finally
        {
            clock.Stop(); cts.Dispose(); _scan = null;
            foreach (var r in rings) r.SetScan(-1);
            DrivesTitle.Text = "Choose drives to scan"; ScanBtn.Style = (Style)FindResource("Act"); DrivesPicked();
        }
    }

    // ---------- navigation ----------
    void NavChanged(object s, RoutedEventArgs e)
    {
        if (PageApps == null) return;
        foreach (var (nav, page) in new (RadioButton, Grid)[] { (NavDrives, PageDrives), (NavMap, PageMap), (NavFiles, PageFiles), (NavApps, PageApps) })
            page.Visibility = nav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }
    void CloseClick(object s, RoutedEventArgs e) => Close();
    void MinClick(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaxClick(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // ---------- storage map ----------
    void GoTo(Node? n)
    {
        _at = n;
        IReadOnlyList<Node> items = n?.Children ?? _roots.OrderByDescending(r => r.Size).ToList();
        long size = n?.Size ?? _roots.Sum(r => r.Size);
        MapTitle.Text = $"{Format.Size(size)} in {(n == null ? "all drives" : n.Name.TrimEnd('\\'))}";
        Map.Show(items, n?.SmallSize ?? 0, n?.SmallFiles ?? 0);
        long biggest = items.Count > 0 ? items[0].Size : 0;
        MapList.ItemsSource = items.Select(i => new NodeRow(i, biggest, _sel)).ToList();
        Crumbs.Children.Clear();
        var trail = new List<Node?>(); for (var p = n; p != null; p = p.Parent) trail.Insert(0, p);
        if (_roots.Count > 1) trail.Insert(0, null);
        for (int i = 0; i < trail.Count; i++)
        {
            var to = trail[i]; var name = to == null ? "All drives" : to.Name.TrimEnd('\\');
            if (i > 0) Crumbs.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = (System.Windows.Media.FontFamily)FindResource("Glyphs"), FontSize = 9, Foreground = Theme.B(Theme.Dim), VerticalAlignment = VerticalAlignment.Center, Margin = new(5, 1, 5, 0) });
            if (i == trail.Count - 1) Crumbs.Children.Add(new TextBlock { Text = name, Foreground = Theme.B(Theme.Dim), FontSize = 15, Margin = new(3, 4, 3, 4) });
            else { var b = new Button { Style = (Style)FindResource("Crumb"), Content = name }; b.Click += (_, _) => GoTo(to); Crumbs.Children.Add(b); }
        }
    }
    void Choose(Node n)
    {
        if (_sel.Blocked(n) is { } why) { Say($"{why}."); return; }
        if (n.Parent != null && _sel.Has(n.Parent)) { Say("The folder holding this is already selected."); return; }
        _sel.Set(n, !_sel.Has(n));
    }
    void OpenRow(object s, RoutedEventArgs e) { if ((s as FrameworkElement)?.DataContext is NodeRow { Node.IsFolder: true } r) GoTo(r.Node); }
    void MapListOpen(object s, MouseButtonEventArgs e) { if (MapList.SelectedItem is NodeRow { Node.IsFolder: true } r && e.OriginalSource is not System.Windows.Shapes.Shape) GoTo(r.Node); }
    void MapListKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && MapList.SelectedItem is NodeRow { Node.IsFolder: true } r) GoTo(r.Node);
        else if (e.Key == Key.Space && MapList.SelectedItem is NodeRow q) { Choose(q.Node); e.Handled = true; }
        else if (e.Key == Key.Back && _at != null && (_at.Parent != null || _roots.Count > 1)) GoTo(_at.Parent);
    }

    // ---------- largest files ----------
    List<Node> _largest = [];
    void ShowFiles() { _largest = Scanner.Largest(_roots, 1000); FilterFiles(); }
    void FilterFiles()
    {
        var f = FileFilter.Text.Trim();
        FileList.ItemsSource = _largest.Where(n => f.Length == 0 || n.FullPath.Contains(f, StringComparison.OrdinalIgnoreCase)).Select(n => new NodeRow(n, 0, _sel)).ToList();
    }
    void FileFilterChanged(object s, TextChangedEventArgs e) => FilterFiles();
    void RevealRow(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is NodeRow r)
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{r.Node.FullPath}\"") { UseShellExecute = false });
    }

    // ---------- apps ----------
    IEnumerable<InstalledApp> AppsHere => _apps.Where(a => a.Drive == "" || _scanned.Contains(a.Drive));
    void ShowVerdictChips()
    {
        string T(Verdict v) => $"{AppRow.Label(v)} ({AppsHere.Count(a => a.Verdict == v)})";
        Chips<Verdict?>(VerdictChips, "verdict", [(T(Verdict.LikelyUnused), Verdict.LikelyUnused), (T(Verdict.NotSure), Verdict.NotSure), (T(Verdict.InUse), Verdict.InUse), ($"All ({AppsHere.Count()})", null)], _show, v => { _show = v; ShowApps(); });
    }
    void ShowApps()
    {
        var f = AppFilter.Text.Trim();
        var rows = AppsHere.Where(a => (_show == null || a.Verdict == _show) && (f.Length == 0 || a.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || a.Publisher.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(a => a.Size).Select(a => new AppRow(a, _sel)).ToList();
        AppList.ItemsSource = rows;
        AppsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var unused = AppsHere.Where(a => a.Verdict == Verdict.LikelyUnused).ToList();
        AppsTitle.Text = unused.Count == 0 ? "Apps" : $"{Format.Size(unused.Sum(a => a.Size))} in likely unused apps";
    }
    void AppFilterChanged(object s, TextChangedEventArgs e) => ShowApps();
    async Task JudgeApps()
    {
        if (_apps.Count == 0) return;
        DayChips.IsEnabled = false;
        try { var a = _apps; int d = _days; await Task.Run(() => AppCatalog.Inspect(a, d, default, f => Find(f)?.Size)); } finally { DayChips.IsEnabled = true; }
        ShowVerdictChips(); ShowApps();
    }

    // ---------- selection ----------
    void SelectionChanged()
    {
        Tray.Visibility = _sel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TrayText.Text = $"{Format.Count(_sel.Count, "item", "items")} selected, {Format.Size(_sel.Size)}";
        Map.InvalidateVisual();
        foreach (var l in new[] { MapList, FileList, AppList }) foreach (var r in l.ItemsSource?.OfType<Row>() ?? []) r.Refresh();
    }
    void ClearClick(object s, RoutedEventArgs e) => _sel.Clear();
}
