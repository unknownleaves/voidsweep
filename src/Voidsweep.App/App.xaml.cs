using System.IO;
using System.Windows;
using Voidsweep.Core;

namespace Voidsweep.App;

public partial class App : Application
{
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Voidsweep");

    public static void Log(string text)
    {
        try { Directory.CreateDirectory(DataFolder); File.AppendAllText(Path.Combine(DataFolder, "log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}"); } catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        int shots = Array.IndexOf(e.Args, "--screenshots");
        DispatcherUnhandledException += (_, x) =>
        {
            Log("Error: " + x.Exception);
            x.Handled = true;
            if (shots >= 0) { Console.Error.WriteLine(x.Exception); File.WriteAllText(Path.Combine(e.Args[shots + 1], "error.txt"), x.Exception.ToString()); Environment.Exit(1); }
            MessageBox.Show("Something went wrong, and Voidsweep stopped that step.\n\n" + x.Exception.Message, "Voidsweep", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        WindowsLockBreaker.EnableRights();
        var w = new MainWindow();
        MainWindow = w;
        w.Show();
        if (shots >= 0) w.TakeScreenshots(e.Args[shots + 1]);
    }
}
