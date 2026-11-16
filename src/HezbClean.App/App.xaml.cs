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
        DispatcherUnhandledException += (_, args) => LogError(args.Exception);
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

        var viewModel = new MainViewModel(settingsService, settings);
        var window = new MainWindow { DataContext = viewModel };

        var iconFile = Path.Combine(AppContext.BaseDirectory, "Assets", "hezb.ico");
        if (File.Exists(iconFile))
        {
            window.Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri(iconFile, UriKind.Absolute));
        }

        foreach (var argument in e.Args)
        {
            if (argument.StartsWith("--screen=", StringComparison.OrdinalIgnoreCase))
            {
                viewModel.NavigateFresh(argument["--screen=".Length..]);
                break;
            }
        }

        window.Show();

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

    private static void LogError(Exception? exception)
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
