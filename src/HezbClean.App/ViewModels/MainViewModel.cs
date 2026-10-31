namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Interfaces;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;
using HezbClean.Core.Sample;
using HezbClean.Core.Scanning;

public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly IScanService _scanService;
    private readonly ICleanupExecutor _executor;
    private readonly ReportExporter _exporter = new();
    private object _currentViewModel = null!;
    private NavItemViewModel? _selectedNav;
    private bool _suppressNavigation;
    private bool _isDemo = true;
    private bool _openPlanAfterScan;
    private string _currentKey = "Dashboard";
    private readonly DispatcherTimer _scheduledTimer;
    private DateTime _nextScheduledScan;

    public MainViewModel(SettingsService settingsService, AppSettings settings)
    {
        _settingsService = settingsService;
        _settings = settings;
        _scanService = new NativeScanService(RuleCatalog.Default, settings.Parallelism);
        _executor = new RealCleanupExecutor(RuleCatalog.Default, new ElevatedAdminRunner());
        _scheduledTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _scheduledTimer.Tick += (_, _) => OnScheduledTick();

        NavItems = new ObservableCollection<NavItemViewModel>
        {
            new("Dashboard", "\uE80F"),
            new("Scan", "\uE721"),
            new("Results", "\uE8FD"),
            new("Plan", "\uE73E"),
            new("Report", "\uE8A5"),
            new("Settings", "\uE713")
        };

        ScanNowCommand = new RelayCommand(StartScan);
        SetLanguageCommand = new RelayCommand(parameter => SetLanguage(parameter as string));

        BuildViewModels();
        ShowScreen("Dashboard");
        ApplySchedule(settings.ScheduledScanHours);
    }

    public ObservableCollection<NavItemViewModel> NavItems { get; }

    public object CurrentViewModel
    {
        get => _currentViewModel;
        private set => SetProperty(ref _currentViewModel, value);
    }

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
    public ICommand SetLanguageCommand { get; }

    private DashboardViewModel DashboardVM { get; set; } = null!;
    private ScanViewModel ScanVM { get; set; } = null!;
    private ResultsViewModel ResultsVM { get; set; } = null!;
    private CategoryDetailViewModel DetailVM { get; set; } = null!;
    private CleanupPlanViewModel PlanVM { get; set; } = null!;
    private ExecutionViewModel ExecVM { get; set; } = null!;
    private ReportViewModel ReportVM { get; set; } = null!;
    private SettingsViewModel SettingsVM { get; set; } = null!;

    public void NavigateFresh(string key)
    {
        switch (key.ToLowerInvariant())
        {
            case "scan":
                ShowScreen("Scan");
                break;
            case "results":
                ResultsVM.EnsureDemoData();
                IsDemo = ResultsVM.IsPreview;
                ShowScreen("Results");
                break;
            case "details":
                ResultsVM.EnsureDemoData();
                IsDemo = ResultsVM.IsPreview;
                var category = ResultsVM.Rows.FirstOrDefault(r => r.Safety != SafetyLevel.Keep)?.Category
                               ?? DemoData.CreateCategories().First();
                DetailVM.Load(category);
                ShowScreen("Details");
                break;
            case "plan":
                ResultsVM.EnsureDemoData();
                ResultsVM.SelectSafeCommand.Execute(null);
                IsDemo = ResultsVM.IsPreview;
                PlanVM.Load(ResultsVM.GetSelectedCategories(), IsDemo);
                ShowScreen("Plan");
                break;
            case "execution":
                ResultsVM.EnsureDemoData();
                ResultsVM.SelectSafeCommand.Execute(null);
                IsDemo = ResultsVM.IsPreview;
                var selected = ResultsVM.GetSelectedCategories();
                PlanVM.Load(selected, IsDemo);
                ExecVM.Start(new CleanupPlan(CleanupPlanner.CreateActions(selected, IsDemo, RuleCatalog.Default)));
                ShowScreen("Execution");
                break;
            case "report":
                IsDemo = true;
                ReportVM.Load(DemoData.CreateDemoReport(), true);
                ShowScreen("Report");
                break;
            case "settings":
                ShowScreen("Settings");
                break;
            default:
                ShowScreen("Dashboard");
                break;
        }
    }

    private void BuildViewModels()
    {
        DashboardVM = new DashboardViewModel();
        DashboardVM.ScanRequested += StartScan;
        DashboardVM.ViewAllRequested += () =>
        {
            ResultsVM.EnsureDemoData();
            IsDemo = ResultsVM.IsPreview;
            ShowScreen("Results");
        };
        DashboardVM.OpenCategoryRequested += id =>
        {
            ResultsVM.EnsureDemoData();
            ResultsVM.SelectOnly(id);
            IsDemo = ResultsVM.IsPreview;
            ShowScreen("Results");
        };

        ScanVM = new ScanViewModel(_scanService);
        ScanVM.Completed += result =>
        {
            ScanLog.Write(result);
            DashboardVM.UpdateFromScan(result);
            ResultsVM.Load(result);
            IsDemo = result.IsPreview;

            if (_openPlanAfterScan)
            {
                _openPlanAfterScan = false;
                ResultsVM.SelectSafeCommand.Execute(null);
                PlanVM.Load(ResultsVM.GetSelectedCategories(), false);
                ShowScreen("Plan");
            }
            else
            {
                ShowScreen("Results");
            }
        };

        ResultsVM = new ResultsViewModel();
        ResultsVM.DetailsRequested += row =>
        {
            DetailVM.Load(row.Category, ResultsVM.IsPreview);
            ShowScreen("Details");
        };
        ResultsVM.CreatePlanRequested += (actions, isPreview) =>
        {
            PlanVM.LoadActions(actions);
            IsDemo = isPreview;
            ShowScreen("Plan");
        };

        DetailVM = new CategoryDetailViewModel(_settings.RelocateRoot);
        DetailVM.BackRequested += () => ShowScreen("Results");
        DetailVM.ItemsToPlanRequested += items =>
        {
            var preview = ResultsVM.IsPreview;
            var actions = items
                .Select(item => CleanupPlanner.CreateTargetAction(
                    item.Category,
                    item.Path,
                    item.SizeBytes,
                    preview,
                    RuleCatalog.Default))
                .Where(action => action is not null)
                .Cast<CleanupAction>()
                .ToList();

            if (actions.Count == 0)
            {
                return;
            }

            PlanVM.LoadActions(actions);
            IsDemo = preview;
            ShowScreen("Plan");
        };
        DetailVM.ItemMoveRequested += item =>
        {
            var action = CleanupPlanner.CreateMoveAction(
                item.Category,
                item.Path,
                item.SizeBytes,
                ResultsVM.IsPreview,
                _settings.RelocateRoot,
                RuleCatalog.Default);

            if (action is null)
            {
                return;
            }

            PlanVM.LoadActions(new[] { action });
            IsDemo = action.IsPreview;
            ShowScreen("Plan");
        };

        PlanVM = new CleanupPlanViewModel();
        PlanVM.ApplyRequested += plan =>
        {
            ExecVM.Start(plan);
            ShowScreen("Execution");
        };
        PlanVM.CancelRequested += () => ShowScreen("Results");

        ExecVM = new ExecutionViewModel(_executor);
        ExecVM.Completed += report =>
        {
            ReportVM.Load(report, IsDemo);
            ShowScreen("Report");
        };

        ReportVM = new ReportViewModel(_exporter);
        ReportVM.RescanRequested += StartScan;

        SettingsVM = new SettingsViewModel(_settingsService, _settings, OnSettingsSaved);
    }

    private void ShowScreen(string key)
    {
        if (key.Equals("Scan", StringComparison.OrdinalIgnoreCase))
        {
            ScanVM.ResetDisplay();
        }

        _currentKey = key;
        object viewModel = key switch
        {
            "Scan" => ScanVM,
            "Results" => ResultsVM,
            "Plan" => PlanVM,
            "Report" => ReportVM,
            "Settings" => SettingsVM,
            "Details" => DetailVM,
            "Execution" => ExecVM,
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
        var current = _currentKey;
        IsDemo = true;
        BuildViewModels();
        NavigateFresh(current);
    }

    private void OnSettingsSaved(AppSettings settings)
    {
        LocalizationService.SetLanguage(settings.Language);
        var current = _currentKey;
        IsDemo = true;
        BuildViewModels();
        NavigateFresh(current);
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
        if (ScanVM.IsScanning)
        {
            return;
        }

        try
        {
            var result = await _scanService.ScanAsync(
                DashboardVM.SelectedDrive.Name,
                false,
                null,
                CancellationToken.None);

            ScanLog.Write(result);
            DashboardVM.UpdateFromScan(result);
            ResultsVM.Load(result);
            IsDemo = false;
        }
        catch
        {
            // a scheduled scan failure must stay silent
        }
    }
}
