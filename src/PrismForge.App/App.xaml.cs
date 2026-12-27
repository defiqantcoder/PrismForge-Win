using System.IO;
using System.Windows;
using System.Windows.Threading;
using PrismForge.Core.Data;

namespace PrismForge.App;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnUnhandledException;
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            string logPath = Path.Combine(AppPaths.LogsDir, $"crash_{DateTime.Now:yyyyMMdd_HHmmss}.log");
            File.WriteAllText(logPath, e.Exception.ToString());
        }
        catch { }

        MessageBox.Show(
            $"PrismForge encountered an unexpected error:\n\n{e.Exception.Message}\n\nDetails were saved to:\n{AppPaths.LogsDir}",
            "PrismForge Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
