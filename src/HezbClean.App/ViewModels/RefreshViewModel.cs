namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Booster.Hosting;

/// <summary>One app name with all its processes; unticked by default.</summary>
public sealed class RefreshAppRowViewModel : ObservableObject
{
    private bool _isSelected;

    public RefreshAppRowViewModel(string name, IReadOnlyList<RefreshApp> processes, Action changed)
    {
        Name = name;
        Pids = processes.Select(p => p.Pid).ToList();
        Detail = processes.Count > 1
            ? string.Format(LocalizationService.T("Refresh.ProcessCount"), processes.Count)
            : processes[0].Path;
        Changed = changed;
    }

    private Action Changed { get; }
    public string Name { get; }
    public string Detail { get; }
    public IReadOnlyList<int> Pids { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                Changed();
            }
        }
    }
}

/// <summary>"Refresh PC" tab: preview, confirm, run, before/after report.</summary>
public sealed class RefreshViewModel : ObservableObject
{
    private readonly BoosterHost _host;
    private bool _closeAutoClose = true, _trim = true, _dns = true, _explorer;
    private bool _isConfirming, _isRunning, _isLoading, _hasReport;
    private string _beforeText = string.Empty, _autoCloseText = string.Empty, _confirmText = string.Empty;
    private string _reportHeadline = string.Empty, _reportRam = string.Empty, _reportProcesses = string.Empty,
        _reportApps = string.Empty, _reportAdvice = string.Empty;
    private RefreshPreview? _preview;

    public RefreshViewModel(BoosterHost host)
    {
        _host = host;
        Apps = new ObservableCollection<RefreshAppRowViewModel>();
        ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !IsRunning && !IsLoading);
        StartCommand = new RelayCommand(AskConfirm, () => !IsRunning && !IsLoading && _preview is not null);
        ConfirmCommand = new AsyncRelayCommand(RunAsync, () => IsConfirming && !IsRunning);
        CancelCommand = new RelayCommand(() => IsConfirming = false);
        OptionsCommand = new RelayCommand(() => OptionsRequested?.Invoke());
    }

    public ObservableCollection<RefreshAppRowViewModel> Apps { get; }
    public ICommand ReloadCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OptionsCommand { get; }

    /// <summary>The steps and app list sit in the Tweaks tab; this asks the page to show it.</summary>
    public event Action? OptionsRequested;

    public bool CloseAutoClose { get => _closeAutoClose; set => SetProperty(ref _closeAutoClose, value); }
    public bool TrimMemory { get => _trim; set => SetProperty(ref _trim, value); }
    public bool FlushDns { get => _dns; set => SetProperty(ref _dns, value); }
    public bool RestartExplorer { get => _explorer; set => SetProperty(ref _explorer, value); }

    public bool IsConfirming { get => _isConfirming; private set { if (SetProperty(ref _isConfirming, value)) { RaiseCommands(); OnPropertyChanged(nameof(ShowActions)); } } }
    public bool IsRunning { get => _isRunning; private set { if (SetProperty(ref _isRunning, value)) { RaiseCommands(); OnPropertyChanged(nameof(ShowActions)); } } }
    public bool IsLoading { get => _isLoading; private set { if (SetProperty(ref _isLoading, value)) RaiseCommands(); } }
    public bool HasReport { get => _hasReport; private set => SetProperty(ref _hasReport, value); }
    public bool ShowActions => !IsConfirming && !IsRunning;
    public bool HasApps => Apps.Count > 0;

    public string BeforeText { get => _beforeText; private set => SetProperty(ref _beforeText, value); }
    public string AutoCloseText { get => _autoCloseText; private set => SetProperty(ref _autoCloseText, value); }
    public string ConfirmText { get => _confirmText; private set => SetProperty(ref _confirmText, value); }
    public string ReportHeadline { get => _reportHeadline; private set => SetProperty(ref _reportHeadline, value); }
    public string ReportRam { get => _reportRam; private set => SetProperty(ref _reportRam, value); }
    public string ReportProcesses { get => _reportProcesses; private set => SetProperty(ref _reportProcesses, value); }
    public string ReportApps { get => _reportApps; private set => SetProperty(ref _reportApps, value); }
    public string ReportAdvice { get => _reportAdvice; private set => SetProperty(ref _reportAdvice, value); }
    public bool HasAdvice => !string.IsNullOrEmpty(_reportAdvice);

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var preview = await Task.Run(() => _host.Refresh.Preview(_host.Settings)).ConfigureAwait(true);
            _preview = preview;

            Apps.Clear();
            foreach (var group in preview.Other.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
            {
                Apps.Add(new RefreshAppRowViewModel(group.Key, group.ToList(), UpdateConfirmText));
            }

            BeforeText = string.Format(LocalizationService.T("Refresh.Before"),
                (preview.Before.AvailableMb / 1024).ToString("0.0"),
                (preview.Before.TotalMb / 1024).ToString("0.0"),
                preview.ProcessCount,
                FormatUptime(preview.Uptime));
            AutoCloseText = preview.AutoClose.Count == 0
                ? LocalizationService.T("Refresh.AutoCloseNone")
                : string.Format(LocalizationService.T("Refresh.AutoCloseSome"), preview.AutoClose.Count,
                    string.Join(", ", preview.AutoClose.Select(a => a.Name).Distinct().Take(6)));
            OnPropertyChanged(nameof(HasApps));
            UpdateConfirmText();
        }
        catch (Exception exception)
        {
            BeforeText = exception.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private int SelectedProcessCount => Apps.Where(a => a.IsSelected).Sum(a => a.Pids.Count);

    private void UpdateConfirmText()
    {
        var selected = Apps.Count(a => a.IsSelected);
        ConfirmText = selected == 0
            ? LocalizationService.T("Refresh.ConfirmSafe")
            : string.Format(LocalizationService.T("Refresh.ConfirmForce"), selected);
    }

    private void AskConfirm()
    {
        UpdateConfirmText();
        IsConfirming = true;
    }

    private async Task RunAsync()
    {
        IsConfirming = false;
        IsRunning = true;
        HasReport = false;
        try
        {
            var force = Apps.Where(a => a.IsSelected).SelectMany(a => a.Pids).ToHashSet();
            var options = new RefreshOptions(CloseAutoClose, TrimMemory, FlushDns, RestartExplorer);
            var report = await _host.Refresh.RunAsync(_host.Settings, options, force).ConfigureAwait(true);
            ShowReport(report, options);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            ReportHeadline = exception.Message;
            HasReport = true;
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void ShowReport(RefreshReport r, RefreshOptions options)
    {
        ReportHeadline = LocalizationService.T("Refresh.Done");
        ReportRam = string.Format(LocalizationService.T("Refresh.ReportRam"),
            (r.Before.AvailableMb / 1024).ToString("0.0"), (r.After.AvailableMb / 1024).ToString("0.0"),
            r.FreedMb.ToString("0"));
        ReportProcesses = string.Format(LocalizationService.T("Refresh.ReportProcesses"),
            r.ProcessesBefore, r.ProcessesAfter);
        ReportApps = string.Format(LocalizationService.T("Refresh.ReportApps"), r.Closed, r.ForceEnded, r.Refused)
                     + (options.TrimMemory && !r.MemoryPurged ? "  ·  " + LocalizationService.T("Refresh.NeedAdminPurge") : string.Empty);
        ReportAdvice = (r.RebootAdvised
            ? string.Format(LocalizationService.T("Refresh.RebootAdvice"), FormatUptime(r.Uptime))
            : LocalizationService.T("Refresh.NoRebootNeeded")) + " " + LocalizationService.T("Refresh.TrimNote");
        OnPropertyChanged(nameof(HasAdvice));
        HasReport = true;
    }

    private static string FormatUptime(TimeSpan t) => t.TotalDays >= 1
        ? string.Format(LocalizationService.T("Refresh.UptimeDays"), (int)t.TotalDays, t.Hours)
        : string.Format(LocalizationService.T("Refresh.UptimeHours"), (int)t.TotalHours, t.Minutes);

    private void RaiseCommands()
    {
        (ReloadCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StartCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ConfirmCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }
}
