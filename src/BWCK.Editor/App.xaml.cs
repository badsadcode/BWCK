using System.Windows;
using System.Windows.Threading;

namespace BWCK.Editor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A level editor should never take your unsaved map down with it: report, keep running.
        DispatcherUnhandledException += OnUnhandled;
        BWCK.Generator.Bwck.BlueprintGenerator.Register(); // "generated" blueprint items
        var window = new MainWindow(e.Args.FirstOrDefault());
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BWCK", "error.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.AppendAllText(log, $"[{DateTime.Now:u}] {e.Exception}\n\n");
        }
        catch { /* logging must not throw */ }
        MessageBox.Show(MainWindow, $"Something went wrong:\n\n{e.Exception.Message}\n\nThe editor will keep running. Consider saving your work under a new name.\n(Details in %LOCALAPPDATA%\\BWCK\\error.log)",
            "BWCK", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
