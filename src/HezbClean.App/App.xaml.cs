namespace HezbClean.App;

using System.IO;
using System.Windows;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.App.ViewModels;

public partial class App : Application
{
    private BackgroundMode? _background;

    /// <summary>The user chose Exit (tray menu): closing the window really quits.</summary>
    public static bool QuitRequested { get; private set; }

    /// <summary>Tray icon of the running app (null in the link-check and uninstall modes).</summary>
    public static BackgroundMode? Background => (Current as App)?._background;

    public App()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogError(args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogError(args.ExceptionObject as Exception);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppPaths.EnsureCreated();

        var settingsService = new SettingsService();
        var settings = settingsService.Load();
        LocalizationService.SetLanguage(settings.Language);
        ThemeService.Apply(ThemeService.Parse(settings.Theme));

        // Run by the uninstaller: drop the per-user browser registration.
        if (e.Args.Any(argument => argument.Equals("--unregister-link-guard", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                HezbClean.Core.LinkGuard.BrowserIntegration.Unregister();
                BackgroundMode.SetStartWithWindows(false);
            }
            catch
            {
                // nothing registered or registry locked: uninstall continues
            }

            Shutdown();
            return;
        }

        // Started by Windows as the user's browser: check the link, no main window.
        var openUrlIndex = Array.FindIndex(e.Args, argument =>
            argument.Equals(HezbClean.Core.LinkGuard.BrowserIntegration.OpenUrlArgument, StringComparison.OrdinalIgnoreCase));
        if (openUrlIndex >= 0)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var url = openUrlIndex + 1 < e.Args.Length ? e.Args[openUrlIndex + 1] : string.Empty;
            LinkGuardRunner.Run(url, settings);
            Shutdown();
            return;
        }

        // Link Guard was enabled from an older build or another folder: point the
        // Windows registration at this install (and its fast launcher).
        try
        {
            if (Environment.ProcessPath is { } appExe)
            {
                HezbClean.Core.LinkGuard.BrowserIntegration.EnsureCurrent(appExe);
            }
        }
        catch
        {
            // registry unavailable: protection keeps using the old command
        }

        // "Restart as admin" starts this copy before the old one has exited: wait for it.
        WaitForPreviousCopy(e.Args);

        _background = BackgroundMode.Start(ShowMainWindow, QuitFromTray);
        if (_background is null)
        {
            // Already running (maybe only in the tray): it was asked to show its window.
            Shutdown();
            return;
        }

        var viewModel = new MainViewModel(settingsService, settings);
        var window = new MainWindow { DataContext = viewModel };

        foreach (var argument in e.Args)
        {
            if (argument.StartsWith("--screen=", StringComparison.OrdinalIgnoreCase))
            {
                viewModel.NavigateFresh(argument["--screen=".Length..]);
                break;
            }
        }

        // Started with Windows: stay in the notification area until the user opens the app.
        var startHidden = settings.RunInBackground &&
                          e.Args.Any(argument => argument.Equals(BackgroundMode.TrayArgument, StringComparison.OrdinalIgnoreCase));
        if (!startHidden)
        {
            window.Show();
        }
        else
        {
            _background.WindowHidden(); // starts in the tray: keep the footprint small from the start
        }

        var driveArgument = e.Args.FirstOrDefault(argument =>
            argument.StartsWith("--drive=", StringComparison.OrdinalIgnoreCase));

        if (driveArgument is not null)
        {
            viewModel.SetScanDrive(driveArgument["--drive=".Length..]);
        }

        if (e.Args.Any(argument => argument.Equals("--scan", StringComparison.OrdinalIgnoreCase)))
        {
            viewModel.StartScanNow(e.Args.Any(argument => argument.Equals("--plan", StringComparison.OrdinalIgnoreCase)));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        (MainWindow?.DataContext as MainViewModel)?.ShutdownBooster();
        _background?.Dispose();
        base.OnExit(e);
    }

    private void ShowMainWindow()
    {
        if (MainWindow is not { } window)
        {
            return;
        }

        if (!window.IsVisible)
        {
            window.Show();
            _background?.WindowShown();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private void QuitFromTray()
    {
        QuitRequested = true;
        if (MainWindow is not { } window)
        {
            Shutdown();
            return;
        }

        ShowMainWindow(); // a running cleanup asks first; the question needs a visible window
        window.Close();

        // Still open: the user chose to keep a cleanup running.
        if (window.IsVisible)
        {
            QuitRequested = false;
        }
    }

    private static void WaitForPreviousCopy(string[] args)
    {
        var argument = args.FirstOrDefault(a => a.StartsWith("--after=", StringComparison.OrdinalIgnoreCase));
        if (argument is null || !int.TryParse(argument["--after=".Length..], out var pid))
        {
            return;
        }

        try
        {
            using var previous = System.Diagnostics.Process.GetProcessById(pid);
            previous.WaitForExit(15000);
        }
        catch
        {
            // already gone
        }
    }

        internal static void LogError(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            File.AppendAllText(
                Path.Combine(AppPaths.Logs, "errors.log"),
                $"[{DateTime.Now:O}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // logging must never crash the app
        }
    }
}
