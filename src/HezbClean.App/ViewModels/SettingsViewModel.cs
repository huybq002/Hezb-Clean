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
    private bool _skipOneDrive;
    private bool _skipReparse;
    private double _parallelism;
    private string _exclusions;
    private int _scheduledScanHours;
    private int _adminDismAnalyzeTimeoutMinutes;
    private int _adminDismCleanupTimeoutMinutes;
    private int _adminDiskCleanupTimeoutMinutes;
    private string _savedMessage = string.Empty;

    public SettingsViewModel(SettingsService settingsService, AppSettings settings, Action<AppSettings>? onSaved)
    {
        _settingsService = settingsService;
        _settings = settings;
        _onSaved = onSaved;

        _isVietnamese = !settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        _skipOneDrive = settings.SkipOneDrivePlaceholders;
        _skipReparse = settings.SkipReparsePoints;
        _parallelism = Math.Clamp(settings.Parallelism, 1, 8);
        _exclusions = settings.Exclusions;
        _scheduledScanHours = Math.Clamp(settings.ScheduledScanHours, 0, 24);
        _adminDismAnalyzeTimeoutMinutes = Math.Clamp(settings.AdminDismAnalyzeTimeoutMinutes ?? 15, 1, 240);
        _adminDismCleanupTimeoutMinutes = Math.Clamp(settings.AdminDismCleanupTimeoutMinutes ?? 45, 1, 480);
        _adminDiskCleanupTimeoutMinutes = Math.Clamp(settings.AdminDiskCleanupTimeoutMinutes ?? 20, 1, 240);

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

    public bool SkipOneDrive
    {
        get => _skipOneDrive;
        set => SetProperty(ref _skipOneDrive, value);
    }

    public bool SkipReparse
    {
        get => _skipReparse;
        set => SetProperty(ref _skipReparse, value);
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

    public string Exclusions
    {
        get => _exclusions;
        set => SetProperty(ref _exclusions, value);
    }

    public IReadOnlyList<ScheduleOptionViewModel> ScheduledOptions { get; }

    public int ScheduledScanHours
    {
        get => _scheduledScanHours;
        set => SetProperty(ref _scheduledScanHours, Math.Clamp(value, 0, 24));
    }

    public int AdminDismAnalyzeTimeoutMinutes
    {
        get => _adminDismAnalyzeTimeoutMinutes;
        set => SetProperty(ref _adminDismAnalyzeTimeoutMinutes, Math.Clamp(value, 1, 240));
    }

    public int AdminDismCleanupTimeoutMinutes
    {
        get => _adminDismCleanupTimeoutMinutes;
        set => SetProperty(ref _adminDismCleanupTimeoutMinutes, Math.Clamp(value, 1, 480));
    }

    public int AdminDiskCleanupTimeoutMinutes
    {
        get => _adminDiskCleanupTimeoutMinutes;
        set => SetProperty(ref _adminDiskCleanupTimeoutMinutes, Math.Clamp(value, 1, 240));
    }

    public string SavedMessage
    {
        get => _savedMessage;
        private set => SetProperty(ref _savedMessage, value);
    }

    public string DataRoot => AppPaths.Root;
    public string RulesPath => Path.Combine(AppPaths.Data, "rules.json");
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
                return string.Format(template, AppPaths.Root);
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
        _settings.SkipOneDrivePlaceholders = SkipOneDrive;
        _settings.SkipReparsePoints = SkipReparse;
        _settings.Parallelism = (int)Math.Round(Parallelism);
        _settings.Exclusions = Exclusions;
        _settings.ScheduledScanHours = ScheduledScanHours;
        _settings.AdminDismAnalyzeTimeoutMinutes = AdminDismAnalyzeTimeoutMinutes;
        _settings.AdminDismCleanupTimeoutMinutes = AdminDismCleanupTimeoutMinutes;
        _settings.AdminDiskCleanupTimeoutMinutes = AdminDiskCleanupTimeoutMinutes;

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
