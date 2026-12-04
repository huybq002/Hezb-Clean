namespace HezbClean.App.ViewModels;

using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.Core.Models;

public sealed record ScheduleOptionViewModel(int Hours, string Label);

public sealed class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly Action<AppSettings>? _onSaved;
    private bool _isVietnamese;
    private ThemeMode _theme;
    private double _parallelism;
    private int _scheduledScanHours;
    private bool _runInBackground;
    private bool _startWithWindows;
    private string _savedMessage = string.Empty;

    public SettingsViewModel(SettingsService settingsService, AppSettings settings, Action<AppSettings>? onSaved)
    {
        _settingsService = settingsService;
        _settings = settings;
        _onSaved = onSaved;

        _isVietnamese = !settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        _theme = ThemeService.Parse(settings.Theme);
        _parallelism = Math.Clamp(settings.Parallelism, 1, 8);
        _scheduledScanHours = Math.Clamp(settings.ScheduledScanHours, 0, 24);
        _runInBackground = settings.RunInBackground;
        _startWithWindows = settings.StartWithWindows;

        ScheduledOptions = new[] { 0, 1, 4, 8, 12, 24 }
            .Select(hours => new ScheduleOptionViewModel(
                hours,
                hours == 0
                    ? LocalizationService.T("Settings.ScheduledOff")
                    : string.Format(LocalizationService.T("Settings.ScheduledEvery"), hours)))
            .ToList();

        SaveCommand = new RelayCommand(Save);
        OpenLogsCommand = new RelayCommand(OpenLogs);
    }

    public bool RunInBackground
    {
        get => _runInBackground;
        set
        {
            if (SetProperty(ref _runInBackground, value) && !value)
            {
                StartWithWindows = false; // starting hidden makes no sense without background mode
            }
        }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetProperty(ref _startWithWindows, value);
    }

    public string Title => LocalizationService.T("Settings.Title");
    public string Subtitle => LocalizationService.T("Settings.Subtitle");

    public bool IsVietnamese
    {
        get => _isVietnamese;
        set
        {
            if (SetProperty(ref _isVietnamese, value))
            {
                OnPropertyChanged(nameof(IsEnglish));
            }
        }
    }

    public bool IsEnglish
    {
        get => !_isVietnamese;
        set
        {
            if (value)
            {
                IsVietnamese = false;
            }
        }
    }

    public ThemeMode Theme
    {
        get => _theme;
        set => SetProperty(ref _theme, value);
    }

    public double Parallelism
    {
        get => _parallelism;
        set
        {
            if (SetProperty(ref _parallelism, value))
            {
                OnPropertyChanged(nameof(ParallelismText));
            }
        }
    }

    public string ParallelismText => $"{Parallelism:0}";

    public IReadOnlyList<ScheduleOptionViewModel> ScheduledOptions { get; }

    public int ScheduledScanHours
    {
        get => _scheduledScanHours;
        set => SetProperty(ref _scheduledScanHours, Math.Clamp(value, 0, 24));
    }

    public string SavedMessage
    {
        get => _savedMessage;
        private set => SetProperty(ref _savedMessage, value);
    }

    public string DataRoot => AppPaths.Root;
    public string LogsPath => AppPaths.Logs;

    /// <summary>
    /// About line with the real data root substituted in, so the UI never
    /// claims a wrong drive (the old copy hard-coded "drive H").
    /// </summary>
    public string AboutText
    {
        get
        {
            var template = LocalizationService.T("Settings.AboutBody");
            try
            {
                return string.Format(template, AppPaths.Root, HezbClean.Core.AppInfo.Version);
            }
            catch (FormatException)
            {
                return template;
            }
        }
    }

    public ICommand SaveCommand { get; }
    public ICommand OpenLogsCommand { get; }

    public void NotifySaved()
    {
        SavedMessage = LocalizationService.T("Settings.Saved");
    }

    private void Save()
    {
        _settings.Language = IsVietnamese ? "vi-VN" : "en-US";
        _settings.Theme = Theme.ToString();
        _settings.Parallelism = (int)Math.Round(Parallelism);
        _settings.ScheduledScanHours = ScheduledScanHours;
        _settings.RunInBackground = RunInBackground;
        _settings.StartWithWindows = RunInBackground && StartWithWindows;
        HezbClean.App.Services.BackgroundMode.SetStartWithWindows(_settings.StartWithWindows);

        _settingsService.Save(_settings);
        SavedMessage = LocalizationService.T("Settings.Saved");
        _onSaved?.Invoke(_settings);
    }

    private void OpenLogs()
    {
        try
        {
            AppPaths.EnsureCreated();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Logs}\"") { UseShellExecute = true });
        }
        catch
        {
            // ignore explorer errors
        }
    }
}
