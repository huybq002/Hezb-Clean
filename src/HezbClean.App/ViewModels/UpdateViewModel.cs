namespace HezbClean.App.ViewModels;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.Core.Update;
using Microsoft.Win32;

/// <summary>
/// Finds a newer GitHub Release and, only after the user agrees, downloads and starts
/// its installer. One instance lives as long as the app, so a language change does
/// not lose a running download.
/// </summary>
public sealed class UpdateViewModel : ObservableObject
{
    private readonly Func<bool> _isBusy;
    private readonly Action _showProgress;
    private UpdateInfo? _available;
    private bool _working;
    private string _statusKey = string.Empty;
    private object _statusArgument = string.Empty;

    public UpdateViewModel(Func<bool> isBusy, Action showProgress)
    {
        _isBusy = isBusy;
        _showProgress = showProgress;
        CheckCommand = new AsyncRelayCommand(() => CheckAsync(silent: false));
        InstallCommand = new AsyncRelayCommand(InstallAsync);
    }

    public ICommand CheckCommand { get; }

    public ICommand InstallCommand { get; }

    public bool HasUpdate => _available is not null;

    // Key plus argument, so the text follows a language change.
    public string StatusText => _statusKey.Length == 0
        ? string.Empty
        : string.Format(LocalizationService.T(_statusKey), _statusArgument);

    /// <param name="silent">Startup check: say nothing unless there is an update.</param>
    public async Task CheckAsync(bool silent)
    {
        if (_working)
        {
            return;
        }

        _working = true;
        try
        {
            if (!silent)
            {
                SetStatus("Update.Checking");
            }

            using var client = CreateClient(TimeSpan.FromSeconds(30));
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            _available = await UpdateClient.CheckAsync(client, current, CancellationToken.None);
            OnPropertyChanged(nameof(HasUpdate));

            if (_available is not null)
            {
                SetStatus("Update.Available", _available.Version);
            }
            else if (!silent)
            {
                SetStatus("Update.UpToDate");
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            if (!silent)
            {
                SetStatus("Update.CheckFailed", exception.Message);
            }
        }
        finally
        {
            _working = false;
        }

        if (silent && _available is not null && Ask(_available))
        {
            _showProgress();
            await InstallAsync();
        }
    }

    private async Task InstallAsync()
    {
        if (_working || _available is not { } update)
        {
            return;
        }

        if (_isBusy())
        {
            SetStatus("Update.Busy");
            return;
        }

        _working = true;
        try
        {
            SetStatus("Update.Downloading", 0);
            using var client = CreateClient(TimeSpan.FromMinutes(10));
            var progress = new Progress<double>(percent =>
            {
                // A late report must not overwrite the result of the download.
                if (_working && _statusKey == "Update.Downloading")
                {
                    SetStatus("Update.Downloading", (int)percent);
                }
            });
            var installer = await Task.Run(() => UpdateClient.DownloadAsync(
                client, update, AppPaths.Temp, progress, CancellationToken.None));

            // A cleanup may have started while the file was downloading.
            if (_isBusy())
            {
                SetStatus("Update.Busy");
                return;
            }

            Process.Start(InstallerStart(installer));
            Application.Current.Shutdown();
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
            or IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            // Win32Exception: the user declined the administrator prompt.
            SetStatus("Update.InstallFailed", exception.Message);
        }
        finally
        {
            _working = false;
        }
    }

    // Inno Setup elevates itself only after it has started, so a declined prompt would
    // come after this app already quit. For a per-machine install, elevate up front:
    // declining then throws here and the app stays open.
    private static ProcessStartInfo InstallerStart(string installer)
    {
        var start = new ProcessStartInfo(installer) { UseShellExecute = true };

        // AppId of installer\HezbClean.iss.
        using var machineInstall = Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6F2C8E0B-3D1A-4C8E-9B7F-2A5D4E1C9B63}_is1");
        if (machineInstall is not null)
        {
            start.Verb = "runas";
            start.Arguments = "/ALLUSERS";
        }

        return start;
    }

    private static bool Ask(UpdateInfo update)
        => MessageBox.Show(
            string.Format(LocalizationService.T("Update.Prompt"), update.Version),
            "Hezb Cleaner",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HezbClean");
        return client;
    }

    private void SetStatus(string key, object? argument = null)
    {
        _statusKey = key;
        _statusArgument = argument ?? string.Empty;
        OnPropertyChanged(nameof(StatusText));
    }
}
