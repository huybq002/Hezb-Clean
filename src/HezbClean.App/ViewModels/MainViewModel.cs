namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.Core;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Interfaces;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;
using HezbClean.Core.Scanning;
using HezbClean.Core.Security;

public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly IScanService _scanService;
    private readonly ICleanupExecutor _executor;
    private readonly SecurityScanService _securityScanService;
    private readonly ThreatRemover _threatRemover;
    private readonly ReportExporter _exporter = new();
    private object _currentViewModel = null!;
    private NavItemViewModel? _selectedNav;
    private bool _suppressNavigation;
    private bool _isDemo = false;
    private bool _openPlanAfterScan;
    private bool _confirmWired;
    private string _currentKey = "Dashboard";
    private readonly DispatcherTimer _scheduledTimer;
    private DateTime _nextScheduledScan;
    private bool _scheduledScanRunning;

    public MainViewModel(SettingsService settingsService, AppSettings settings)
    {
        _settingsService = settingsService;
        _settings = settings;
        _scanService = new NativeScanService(RuleCatalog.Default, settings.Parallelism);
        var adminRunner = new ElevatedAdminRunner();
        _executor = new RealCleanupExecutor(RuleCatalog.Default, adminRunner);
        _securityScanService = new SecurityScanService(adminRunner);
        _threatRemover = new ThreatRemover(adminRunner);
        _scheduledTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _scheduledTimer.Tick += (_, _) => OnScheduledTick();

        NavItems = new ObservableCollection<NavItemViewModel>
        {
            new("Dashboard", "\uE80F"),
            new("Booster", "\uE945"),
            new("Results", "\uE8FD"),
            new("Move", "\uE8DE"),
            new("Report", "\uE8A5"),
            new("Security", "\uE83D"),
            new("LinkGuard", "\uE71B"),
            new("Settings", "\uE713")
        };

        ScanNowCommand = new RelayCommand(StartScan);
        ShowCleaningCommand = new RelayCommand(() => ShowScreen("Execution"));
        BoostNowCommand = new RelayCommand(BoostNow);
        SetLanguageCommand = new RelayCommand(parameter => SetLanguage(parameter as string));

        BuildViewModels();
        ShowScreen("Dashboard");
        ApplySchedule(settings.ScheduledScanHours);

        // Keep the offline link blocklists fresh while protection is enabled.
        if (HezbClean.Core.LinkGuard.BrowserIntegration.IsRegistered())
        {
            _ = LinkGuardVM.UpdateBlocklistIfStaleAsync(TimeSpan.FromHours(12));
        }
    }

    public ObservableCollection<NavItemViewModel> NavItems { get; }

    public object CurrentViewModel
    {
        get => _currentViewModel;
        private set
        {
            if (SetProperty(ref _currentViewModel, value))
            {
                OnPropertyChanged(nameof(ShowDiskScanButton));
                OnPropertyChanged(nameof(ShowCleaningBanner));
            }
        }
    }

    /// <summary>A cleaning run is in progress (possibly on another tab).</summary>
    public bool IsCleaning => ExecVM?.IsRunning ?? false;

    // A run finished while the user was on another tab and its result was not opened yet.
    private bool _unseenCleaningResult;

    // Preview flag of the last finished run, for its report (IsDemo is reset after the run).
    private bool _lastRunWasDemo;

    // The newest scan result: view models are rebuilt on a language/settings change and must
    // not lose it. Dropped when a cleaning run makes it stale.
    private ScanResult? _lastScan;

    /// <summary>
    /// Shown on every tab except the cleaning screen itself: while a run is in progress,
    /// and after it finished until the user opens its result.
    /// </summary>
    public bool ShowCleaningBanner => !IsCleaning && _unseenCleaningResult && CurrentViewModel is not ExecutionViewModel;

    public string CleaningText => ExecVM is null
        ? string.Empty
        : IsCleaning
            ? string.Format(LocalizationService.T("Exec.BannerRunning"), ExecVM.OverallText, ExecVM.DurationText)
            : LocalizationService.T("Exec.BannerDone");

    /// <summary>0-100, drives the ring of the cleaning overlay.</summary>
    public double CleaningPercent => ExecVM?.Overall ?? 0;

    public string CleaningPercentText => ExecVM?.OverallText ?? "0%";

    public string CleaningDurationText => ExecVM?.DurationText ?? string.Empty;

    public bool IsStopping => ExecVM?.IsStopping ?? false;

    public string OverlayTitle => LocalizationService.T(IsStopping ? "Exec.OverlayStopping" : "Exec.OverlayTitle");

    public string OverlayHint => LocalizationService.T(IsStopping ? "Exec.OverlayStoppingHint" : "Exec.OverlayHint");

    /// <summary>Called when the user closes the window during a run and chooses to end it.</summary>
    public void StopCleaning() => ExecVM?.RequestStop();

    private void SetUnseenResult(bool value)
    {
        if (_unseenCleaningResult == value)
        {
            return;
        }

        _unseenCleaningResult = value;
        OnPropertyChanged(nameof(CleaningText));
        OnPropertyChanged(nameof(ShowCleaningBanner));
    }

    public ICommand ShowCleaningCommand { get; }

    private void OnExecutionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExecutionViewModel.IsFinished) && ExecVM is { IsFinished: true })
        {
            RefreshAfterCleaning();
        }

        if (e.PropertyName == nameof(ExecutionViewModel.IsFinished) && ExecVM is { } execution)
        {
            // Finished while another tab is open: keep a way back to the result.
            SetUnseenResult(execution.IsFinished && CurrentViewModel is not ExecutionViewModel);
        }

        if (e.PropertyName is nameof(ExecutionViewModel.IsRunning) or nameof(ExecutionViewModel.IsFinished)
            or nameof(ExecutionViewModel.OverallText) or nameof(ExecutionViewModel.DurationText)
            or nameof(ExecutionViewModel.IsStopping))
        {
            OnPropertyChanged(nameof(CleaningPercent));
            OnPropertyChanged(nameof(CleaningPercentText));
            OnPropertyChanged(nameof(CleaningDurationText));
            OnPropertyChanged(nameof(IsStopping));
            OnPropertyChanged(nameof(OverlayTitle));
            OnPropertyChanged(nameof(OverlayHint));
            OnPropertyChanged(nameof(IsCleaning));
            OnPropertyChanged(nameof(CleaningText));
            OnPropertyChanged(nameof(ShowCleaningBanner));
        }
    }

    /// <summary>
    /// The files a scan listed are gone (or the run was stopped halfway), so the scan, results,
    /// details and plan tabs would show things that no longer exist. Start them over and
    /// refresh the drive numbers; the report offers a new scan.
    /// </summary>
    private void RefreshAfterCleaning()
    {
        // The report is opened later ("View report"); it must still know this was a preview run.
        _lastRunWasDemo = IsDemo;
        _lastScan = null;
        var drive = DashboardVM.SelectedDrive.Name;
        var key = _currentKey;

        BuildScanFlow();
        SetScanDrive(drive);
        IsDemo = false;

        // The screen on show may still be bound to a ViewModel that was just replaced.
        if (key is not ("Execution" or "Report" or "Settings" or "Security" or "LinkGuard"))
        {
            ShowScreen(key is "Details" or "Plan" or "Scan" ? "Results" : key);
        }
    }

    /// <summary>"Version 1.2.0" in the current language.</summary>
    public string VersionText => string.Format(LocalizationService.T("App.Version"), HezbClean.Core.AppInfo.Version);

    /// <summary>The header "Scan now" starts the junk/disk scan; it does not belong on the Security tab.</summary>
    public bool ShowDiskScanButton => CurrentViewModel is not (SecurityViewModel or LinkGuardViewModel or BoosterViewModel or DashboardViewModel or ScanViewModel);

    public bool IsDemo
    {
        get => _isDemo;
        private set => SetProperty(ref _isDemo, value);
    }

    public NavItemViewModel? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (SetProperty(ref _selectedNav, value) && !_suppressNavigation && value is not null)
            {
                ShowScreen(value.Key);
            }
        }
    }

    public ICommand ScanNowCommand { get; }
    public ICommand BoostNowCommand { get; }
    public ICommand SetLanguageCommand { get; }

    /// <summary>Header "Boost": open the Boost page and start boosting if it is not already.</summary>
    private void BoostNow()
    {
        ShowScreen("Booster");
        BoosterVM.BoostIfIdle();
    }

    /// <summary>Modal delete confirmation, hosted by the main window.</summary>
    public ConfirmCleanupViewModel Confirm { get; } = new();

    private DashboardViewModel DashboardVM { get; set; } = null!;
    private ScanViewModel ScanVM { get; set; } = null!;
    private ResultsViewModel ResultsVM { get; set; } = null!;
    private MoveViewModel MoveVM { get; set; } = null!;
    private CategoryDetailViewModel DetailVM { get; set; } = null!;
    private ExecutionViewModel ExecVM { get; set; } = null!;
    private ReportViewModel ReportVM { get; set; } = null!;
    private SettingsViewModel SettingsVM { get; set; } = null!;
    private SecurityViewModel SecurityVM { get; set; } = null!;
    private LinkGuardViewModel LinkGuardVM { get; set; } = null!;
    private BoosterViewModel BoosterVM { get; set; } = null!;

    /// <summary>
    /// Closing the window keeps the app in the tray when background mode is on and Boost has games to
    /// watch for (without games there is nothing to do in the background).
    /// </summary>
    public bool StayInBackgroundOnClose => _settings.RunInBackground && BoosterVM is { HasNoGames: false };

    /// <summary>App exit: restores session tweaks the Booster applied. Bounded so exit never hangs.</summary>
    public void ShutdownBooster()
    {
        try
        {
            BoosterVM?.ShutdownAsync().Wait(TimeSpan.FromSeconds(8));
        }
        catch
        {
            // the journal restores leftovers on the next start
        }
    }

    public void NavigateFresh(string key)
    {
        switch (key.ToLowerInvariant())
        {
            case "scan":
                ShowScreen("Scan");
                break;
            case "results":
                ShowScreen("Results");
                break;
            case "move":
                ShowScreen("Move");
                break;
            case "details":
                if (!ResultsVM.HasData)
                {
                    ShowScreen("Results");
                    break;
                }

                var category = ResultsVM.Rows.FirstOrDefault(r => r.Safety != SafetyLevel.Keep)?.Category;
                if (category is null)
                {
                    ShowScreen("Results");
                    break;
                }

                DetailVM.Load(category);
                ShowScreen("Details");
                break;
            case "plan":
            case "confirm":
                ShowScreen("Results");
                if (ResultsVM.HasData)
                {
                    ResultsVM.SelectSafeCommand.Execute(null);
                    ResultsVM.DeleteCommand.Execute(null);
                }

                break;
            case "execution":
                if (ExecVM.IsRunning || ExecVM.HasSteps)
                {
                    // Re-entering after a rebuild (language, settings): show the run, never start another.
                    ShowScreen("Execution");
                    break;
                }

                if (!ResultsVM.HasData)
                {
                    ShowScreen("Results");
                    break;
                }

                ResultsVM.SelectSafeCommand.Execute(null);
                var selected = ResultsVM.GetSelectedCategories();
                IsDemo = false;
                ExecVM.Start(new CleanupPlan(
                    CleanupPlanner.CreateActions(selected, false, RuleCatalog.Default)));
                ShowScreen("Execution");
                break;
            case "report":
                ShowScreen("Report");
                break;
            case "settings":
                ShowScreen("Settings");
                break;
            case "security":
                ShowScreen("Security");
                break;
            case "linkguard":
                ShowScreen("LinkGuard");
                break;
            case "booster":
                ShowScreen("Booster");
                break;
            default:
                ShowScreen("Dashboard");
                break;
        }
    }

    private void BuildViewModels()
    {
        BuildScanFlow();
        BuildRunAndSettings();

        // Sidebar titles are read once per item: tell them the language may have changed.
        foreach (var item in NavItems)
        {
            item.Refresh();
        }
    }

    /// <summary>
    /// Dashboard, scan, results, details and plan: everything that describes one scan.
    /// Rebuilt after a cleaning run, because its data (sizes, items, plan) is then stale.
    /// </summary>
    private void BuildScanFlow()
    {
        DashboardVM = new DashboardViewModel();
        DashboardVM.ScanRequested += StartScan;
        DashboardVM.BoostRequested += BoostNow;
        DashboardVM.ViewAllRequested += () =>
        {
            ShowScreen("Results");
        };
        DashboardVM.OpenCategoryRequested += id =>
        {
            if (ResultsVM.HasData)
            {
                ResultsVM.SelectOnly(id);
            }

            ShowScreen("Results");
        };

        ScanVM = new ScanViewModel(_scanService);
        ScanVM.Completed += result =>
        {
            _lastScan = result;
            ScanLog.Write(result);
            DashboardVM.UpdateFromScan(result);
            ResultsVM.Load(result);
            MoveVM.Load(result);
            IsDemo = result.IsPreview;

            ShowScreen("Results");
            if (_openPlanAfterScan)
            {
                _openPlanAfterScan = false;
                ResultsVM.SelectSafeCommand.Execute(null);
                ResultsVM.DeleteCommand.Execute(null);
            }
        };

        MoveVM = new MoveViewModel(_settings.RelocateRoot);
        MoveVM.CreatePlanRequested += (actions, isPreview) =>
        {
            IsDemo = isPreview;
            Confirm.Open(actions);
        };

        ResultsVM = new ResultsViewModel();
        ResultsVM.DetailsRequested += row =>
        {
            DetailVM.Load(row.Category, ResultsVM.IsPreview);
            ShowScreen("Details");
        };
        ResultsVM.DeleteRequested += (actions, isPreview) =>
        {
            IsDemo = isPreview;
            Confirm.Open(actions);
        };

        DetailVM = new CategoryDetailViewModel(_settings.RelocateRoot);
        DetailVM.BackRequested += () => ShowScreen("Results");
        DetailVM.ItemsToDeleteRequested += items =>
        {
            var preview = ResultsVM.IsPreview;
            var actions = new List<CleanupAction>();

            foreach (var item in items)
            {
                if (CleanupPlanner.IsDriveFolderCategory(item.Category.Id))
                {
                    if (CleanupPlanner.CreateMoveAction(
                            item.Category,
                            item.Path,
                            item.SizeBytes,
                            preview,
                            MoveVM.DestinationRoot,
                            RuleCatalog.Default) is { } moveAction)
                    {
                        actions.Add(moveAction);
                    }

                    continue;
                }

                if (CleanupPlanner.CreateTargetAction(
                        item.Category,
                        item.Path,
                        item.SizeBytes,
                        preview,
                        RuleCatalog.Default) is { } action)
                {
                    actions.Add(action);
                }
            }

            if (actions.Count == 0)
            {
                return;
            }

            IsDemo = preview;
            Confirm.Open(actions);
        };
        DetailVM.ItemMoveRequested += item =>
        {
            var action = CleanupPlanner.CreateMoveAction(
                item.Category,
                item.Path,
                item.SizeBytes,
                ResultsVM.IsPreview,
                MoveVM.DestinationRoot,
                RuleCatalog.Default);

            if (action is null)
            {
                return;
            }

            IsDemo = action.IsPreview;
            Confirm.Open(new[] { action });
        };

        // The confirm popup is long-lived (MainWindow binds to it), so wire it once.
        if (!_confirmWired)
        {
            _confirmWired = true;
            Confirm.Confirmed += plan =>
            {
                // Already cleaning: go back to that run instead of starting a second one.
                if (!ExecVM.IsRunning)
                {
                    ExecVM.Start(plan);
                }

                ShowScreen("Execution");
            };
        }
    }

    private void BuildRunAndSettings()
    {
        // A cleaning run keeps going while the UI is rebuilt (language, settings): keep
        // its ViewModel so the progress is not orphaned.
        if (ExecVM is not { IsRunning: true })
        {
            if (ExecVM is not null)
            {
                ExecVM.PropertyChanged -= OnExecutionChanged;
            }

            _unseenCleaningResult = false;
            ExecVM = new ExecutionViewModel(_executor);
            ExecVM.Completed += report =>
            {
                ReportVM.Load(report, ExecVM.IsFinished ? _lastRunWasDemo : IsDemo);
                ShowScreen("Report");
            };
            ExecVM.PropertyChanged += OnExecutionChanged;
        }

        ReportVM = new ReportViewModel(_exporter);
        ReportVM.RescanRequested += StartScan;

        SettingsVM = new SettingsViewModel(_settingsService, _settings, OnSettingsSaved);

        // A Defender full scan can run for a long time: keep the running
        // instance across language/settings rebuilds instead of orphaning it.
        if (SecurityVM is not { IsBusy: true })
        {
            SecurityVM = new SecurityViewModel(_securityScanService, _threatRemover);
        }

        LinkGuardVM = new LinkGuardViewModel(_settingsService, _settings);
        // The Booster owns live system tweaks: build it once, only re-localize on rebuilds.
        if (BoosterVM is null)
        {
            BoosterVM = new BoosterViewModel(AppRoot.Data);
            _ = BoosterVM.InitializeAsync();
        }
        else
        {
            BoosterVM.Refresh();
        }
    }

    private void ShowScreen(string key)
    {
        if (key.Equals("Scan", StringComparison.OrdinalIgnoreCase))
        {
            ScanVM.ResetDisplay();
        }
        else if (key.Equals("LinkGuard", StringComparison.OrdinalIgnoreCase))
        {
            // The user may have just changed the default browser in Windows Settings.
            LinkGuardVM.Refresh();
        }

        if (key is "Execution" or "Report")
        {
            SetUnseenResult(false);
        }

        Confirm.Close();
        _currentKey = key;
        object viewModel = key switch
        {
            "Scan" => ScanVM,
            "Results" => ResultsVM,
            "Move" => MoveVM,
            "Report" => ReportVM,
            "Settings" => SettingsVM,
            "Details" => DetailVM,
            "Execution" => ExecVM,
            "Security" => SecurityVM,
            "LinkGuard" => LinkGuardVM,
            "Booster" => BoosterVM,
            _ => DashboardVM
        };

        CurrentViewModel = viewModel;

        _suppressNavigation = true;
        SelectedNav = NavItems.FirstOrDefault(n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        _suppressNavigation = false;
    }

    private void StartScan()
    {
        var drive = DashboardVM.SelectedDrive.Name;
        ShowScreen("Scan");
        ScanVM.BeginScan(drive);
    }

    public void SetScanDrive(string drive)
    {
        if (string.IsNullOrWhiteSpace(drive))
        {
            return;
        }

        var normalized = drive.TrimEnd('\\');
        var option = DashboardVM.Drives.FirstOrDefault(d =>
            d.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase));

        if (option is not null)
        {
            DashboardVM.SelectedDrive = option;
        }
    }

    public void StartScanNow(bool openPlanAfterScan = false)
    {
        _openPlanAfterScan = openPlanAfterScan;
        StartScan();
    }

    private void SetLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        if (!string.Equals(_settings.Language, code, StringComparison.OrdinalIgnoreCase))
        {
            _settings.Language = code;
            _settingsService.Save(_settings);
        }

        LocalizationService.SetLanguage(code);
        RebuildKeepingScan();
    }

    /// <summary>
    /// Rebuilds every view model (texts change) but puts the last scan, the chosen drive and
    /// the preview flag back, so switching language does not throw the scan away.
    /// </summary>
    private void RebuildKeepingScan()
    {
        var current = _currentKey;
        var drive = DashboardVM.SelectedDrive.Name;
        var scan = _lastScan;
        var demo = scan?.IsPreview ?? false;

        BuildViewModels();
        SetScanDrive(drive);
        if (scan is not null)
        {
            DashboardVM.UpdateFromScan(scan);
            ResultsVM.Load(scan);
            MoveVM.Load(scan);
        }

        IsDemo = demo;
        OnPropertyChanged(nameof(VersionText));
        NavigateFresh(current);
    }

    private void OnSettingsSaved(AppSettings settings)
    {
        LocalizationService.SetLanguage(settings.Language);
        ThemeService.Apply(ThemeService.Parse(settings.Theme));
        RebuildKeepingScan();
        SettingsVM.NotifySaved();
        ApplySchedule(settings.ScheduledScanHours);
    }

    private void ApplySchedule(int hours)
    {
        if (hours <= 0)
        {
            _scheduledTimer.Stop();
            return;
        }

        _nextScheduledScan = DateTime.Now.AddHours(hours);
        _scheduledTimer.Start();
    }

    private void OnScheduledTick()
    {
        if (_settings.ScheduledScanHours <= 0 || DateTime.Now < _nextScheduledScan)
        {
            return;
        }

        _nextScheduledScan = DateTime.Now.AddHours(_settings.ScheduledScanHours);
        _ = RunScheduledScanAsync();
    }

    private async Task RunScheduledScanAsync()
    {
        // A scan during a cleaning run would list files being deleted, and its result would
        // land in the tabs that are reset when the run ends.
        if (ScanVM.IsScanning || _scheduledScanRunning || IsCleaning)
        {
            return;
        }

        _scheduledScanRunning = true;
        try
        {
            var result = await _scanService.ScanAsync(
                DashboardVM.SelectedDrive.Name,
                false,
                null,
                CancellationToken.None);

            // A manual scan started meanwhile owns the results; drop this one.
            if (ScanVM.IsScanning)
            {
                return;
            }

            ScanLog.Write(result);
            DashboardVM.UpdateFromScan(result);

            // Never swap the results out from under a plan, detail view or a
            // running cleanup that was built from the current selection.
            if (_currentKey is "Details" or "Execution" || Confirm.IsOpen)
            {
                return;
            }

            ResultsVM.Load(result);
            MoveVM.Load(result);
            IsDemo = false;
        }
        catch
        {
            // a scheduled scan failure must stay silent
        }
        finally
        {
            _scheduledScanRunning = false;
        }
    }
}
