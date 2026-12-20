using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidsweep.Core;

namespace Voidsweep.App;

/// <summary>Build check: drives the real window through every screen, and deletes one test folder that it makes itself.</summary>
public partial class MainWindow
{
    public async void TakeScreenshots(string dir)
    {
        const string demo = @"C:\voidsweep-demo";
        async Task Shot(string name)
        {
            await Task.Delay(700); UpdateLayout();
            var b = new RenderTargetBitmap((int)RootGrid.ActualWidth, (int)RootGrid.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            b.Render(RootGrid);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b));
            using var f = File.Create(Path.Combine(dir, name + ".png")); png.Save(f);
        }
        void Must(bool ok, string what) { if (!ok) throw new Exception("Screen check failed: " + what); }

        Directory.CreateDirectory(dir); Directory.CreateDirectory(demo + @"\Old exports");
        File.WriteAllBytes(demo + @"\Old exports\holiday.mp4", new byte[900 << 20]); File.WriteAllBytes(demo + @"\backup.zip", new byte[300 << 20]);
        await Shot("1-drives");
        foreach (var r in AllRings) r.IsChecked = true; DrivesPicked();
        var scan = Scan(); await Task.Delay(2500); await Shot("2-scanning"); await scan;
        Must(_roots.Count > 0 && _roots[0].Size > 1L << 30, "scan found files"); Must(_apps.Count > 5, "apps found");
        GoTo(null); await Shot("3-all-drives");
        GoTo(_roots[0]); await Shot("4-map");
        NavFiles.IsChecked = true; await Shot("5-files");
        NavApps.IsChecked = true; _show = null; ShowVerdictChips(); ShowApps(); await Shot("6-apps");
        var win = _roots[0].Children.First(c => c.Name.Equals("Windows", StringComparison.OrdinalIgnoreCase));
        _sel.Set(win, true); Must(_sel.Count == 0, "Windows cannot be selected");
        NavMap.IsChecked = true;
        var node = Find(demo)!; GoTo(node); long size = _roots[0].Size;
        _sel.Set(node.Children.First(c => c.Name == "Old exports"), true); _sel.Set(node.Children.First(c => c.Name == "backup.zip"), true);
        await Shot("7-selected");
        var app = _apps.FirstOrDefault(a => a.Folder != null && !a.IsStore && a.Blocked == null && a.Size > 50 << 20); if (app != null) _sel.Set(app, true);
        await Review(); Must(!DeleteBtn.IsEnabled, "delete is off before agreeing"); await Shot("8-review");
        if (app != null) _review.First(r => r.Plan?.App == app).Chosen = false; // only the demo folder may go
        Must(Chosen.All(r => r.Node != null && r.Node.FullPath.StartsWith(demo)), "only demo items are chosen");
        SureBox.IsChecked = true; Must(DeleteBtn.IsEnabled, "delete is on after agreeing");
        await DeleteChosen(); await Shot("9-done");
        Must(!File.Exists(demo + @"\backup.zip") && !Directory.Exists(demo + @"\Old exports"), "demo items deleted"); Must(_roots[0].Size < size, "totals updated");
        Must(app == null || Directory.Exists(app.Folder), "unticked app untouched");
        Directory.Delete(demo, true);
        File.Copy(Path.Combine(App.DataFolder, "log.txt"), Path.Combine(dir, "ok.txt"));
        Application.Current.Shutdown();
    }
}
