using System.IO;
using System.Windows;
using System.Windows.Threading;
using WwfLauncher.Core;

namespace WwfLauncher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Report(args.ExceptionObject as Exception);
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Report(e.Exception);
        e.Handled = true;
        Current.Shutdown(1);
    }

    private static void Report(Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(LauncherPaths.SettingsDir);
            var path = Path.Combine(LauncherPaths.SettingsDir, "crash.log");
            File.AppendAllText(path, $"[{DateTimeOffset.UtcNow:O}]\n{exception}\n\n");
            MessageBox.Show(
                $"Лаунчер столкнулся с ошибкой. Журнал: {path}\n\n{exception?.Message}",
                "WWF · Лаунчер", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception)
        {
            // Журнал недоступен — не мешаем приложению завершиться.
        }
    }
}
