namespace HezbClean.App;

using System.IO;
using System.Windows;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.App.ViewModels;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogError(args.Exception);

            // Keep running only once the window is up. A startup failure must still
            // end the process, or it would stay hidden and hold the instance mutex.
            if (MainWindow?.IsLoaded == true)
            {
                args.Handled = true;
                ShowUnexpectedError();
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogError(args.ExceptionObject as Exception);
    }

    private bool _showingError;

    // One dialog at a time: a failing timer or binding can throw over and over.
    private void ShowUnexpectedError()
    {
        if (_showingError)
        {
            return;
        }

        _showingError = true;
        MessageBox.Show(
            string.Format(LocalizationService.T("App.UnexpectedError"), AppPaths.Logs),
            "Hezb Cleaner",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        _showingError = false;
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

        // One main window at a time: two instances would both run Booster tweaks
        // and cleanups against the same journal and data folder.
        _instanceMutex = new Mutex(true, InstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            ActivateRunningInstance();
            _instanceMutex.Dispose();
            _instanceMutex = null;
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

        window.Show();
        _ = viewModel.Update.CheckAsync(silent: true);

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
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private const string InstanceMutexName = @"Local\HezbClean.MainInstance";

    private static Mutex? _instanceMutex;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Brings the window of the already running instance to the front.</summary>
    private static void ActivateRunningInstance()
    {
        try
        {
            var current = System.Diagnostics.Process.GetCurrentProcess();
            foreach (var other in System.Diagnostics.Process.GetProcessesByName(current.ProcessName))
            {
                using (other)
                {
                    if (other.Id == current.Id || other.MainWindowHandle == IntPtr.Zero)
                    {
                        continue;
                    }

                    ShowWindow(other.MainWindowHandle, 9); // SW_RESTORE
                    SetForegroundWindow(other.MainWindowHandle);
                    return;
                }
            }
        }
        catch
        {
            // best effort: the second instance still exits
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
