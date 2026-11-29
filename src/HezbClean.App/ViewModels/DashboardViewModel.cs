namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.Booster.Hosting;
using HezbClean.Core.Models;

public sealed class DashboardViewModel : ObservableObject
{
    private DriveOptionViewModel _selectedDrive;
    private long _recoverableBytes;
    private string _lastScanText;

    public DashboardViewModel()
    {
        Drives = new ObservableCollection<DriveOptionViewModel>(DriveOptionViewModel.Load());
        _selectedDrive = Drives.FirstOrDefault(d => d.Name.Equals("C:", StringComparison.OrdinalIgnoreCase)) ?? Drives[0];
        _lastScanText = "—";

        _recoverableBytes = 0;
        QuickWins = new ObservableCollection<QuickWinViewModel>();

        ScanNowCommand = new RelayCommand(() => ScanRequested?.Invoke());
        BoostCommand = new RelayCommand(() => BoostRequested?.Invoke());
        ViewAllCommand = new RelayCommand(() => ViewAllRequested?.Invoke());
        OpenCategoryCommand = new RelayCommand(parameter =>
        {
            if (parameter is QuickWinViewModel item)
            {
                OpenCategoryRequested?.Invoke(item.Id);
            }
        });
    }

    public event Action? ScanRequested;
    public event Action? BoostRequested;
    public event Action? ViewAllRequested;
    public event Action<string>? OpenCategoryRequested;

    public string Title => LocalizationService.T("Dash.Title");
    public string Subtitle => LocalizationService.T("Dash.Subtitle");

    public ObservableCollection<DriveOptionViewModel> Drives { get; }
    public ObservableCollection<QuickWinViewModel> QuickWins { get; }

    public DriveOptionViewModel SelectedDrive
    {
        get => _selectedDrive;
        set
        {
            if (SetProperty(ref _selectedDrive, value))
            {
                OnPropertyChanged(nameof(FreeText));
                OnPropertyChanged(nameof(TotalText));
                OnPropertyChanged(nameof(UsedText));
                OnPropertyChanged(nameof(UsedPercent));
                OnPropertyChanged(nameof(UsedPercentText));
                OnPropertyChanged(nameof(DriveLabel));
                OnPropertyChanged(nameof(FreeOfTotalText));
                OnPropertyChanged(nameof(UsedFraction));
            }
        }
    }

    public string DriveLabel => SelectedDrive.Label;
    public string FreeText => Formatting.Size(SelectedDrive.FreeBytes);
    public string TotalText => Formatting.Size(SelectedDrive.TotalBytes);
    public string UsedText => Formatting.Size(SelectedDrive.UsedBytes);
    public double UsedPercent => Math.Round(SelectedDrive.UsedPercent, 1);
    public double UsedFraction => Math.Clamp(SelectedDrive.UsedPercent / 100, 0, 1);
    public string UsedPercentText => $"{UsedPercent:0.#}%";
    public string RecoverableText => Formatting.Size(_recoverableBytes);
    public string LastScanText => _lastScanText;

    // ---- live machine readings for the overview gauge badges ----
    private readonly SystemMetrics _metrics = new();
    private DispatcherTimer? _timer;
    private string _cpuText = "—";
    private string _ramText = "—";
    private string _ramSub = string.Empty;

    public string CpuText { get => _cpuText; private set => SetProperty(ref _cpuText, value); }
    public string RamText { get => _ramText; private set => SetProperty(ref _ramText, value); }
    public string RamSub { get => _ramSub; private set => SetProperty(ref _ramSub, value); }

    /// <summary>Gauge glows once a scan found something to reclaim.</summary>
    public bool HasScan => _recoverableBytes > 0;

    public string FreeOfTotalText => string.Format(LocalizationService.T("Dash.FreeOfTotal"), FreeText, TotalText);

    public void StartMetrics()
    {
        if (_timer is not null)
        {
            return;
        }

        UpdateMetrics();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => UpdateMetrics();
        _timer.Start();
    }

    public void StopMetrics()
    {
        _timer?.Stop();
        _timer = null;
    }

    private void UpdateMetrics()
    {
        var sample = _metrics.Sample();
        CpuText = string.Format(LocalizationService.T("Booster.CpuLoad"), sample.CpuPercent.ToString("0"));
        var usedMb = Math.Max(0, sample.TotalMb - sample.AvailableMb);
        RamText = string.Format(LocalizationService.T("Dash.RamUsed"),
            (usedMb / 1024).ToString("0.0"), (sample.TotalMb / 1024).ToString("0.0"));
        RamSub = sample.TotalMb > 0
            ? string.Format(LocalizationService.T("Dash.RamPercent"), (usedMb / sample.TotalMb * 100).ToString("0"))
            : string.Empty;
    }

    public void UpdateFromScan(ScanResult result)
    {
        // "Recoverable" is what the safe groups hold. Installed apps (uninstalling is the user's
        // call) and dangerous groups (Docker disk image...) must not inflate the number.
        _recoverableBytes = result.Categories
            .Where(category => category.Safety == SafetyLevel.Safe)
            .Sum(category => category.SizeBytes);

        QuickWins.Clear();
        foreach (var category in result.Categories
                     .Where(category => category.Safety == SafetyLevel.Safe)
                     .OrderByDescending(category => category.SizeBytes)
                     .Take(4))
        {
            QuickWins.Add(new QuickWinViewModel(category));
        }

        _lastScanText = string.Format(LocalizationService.T("Dash.LastScanAt"), result.FinishedAt.ToString("HH:mm"));
        OnPropertyChanged(nameof(RecoverableText));
        OnPropertyChanged(nameof(LastScanText));
        OnPropertyChanged(nameof(HasScan));
    }

    public ICommand ScanNowCommand { get; }
    public ICommand BoostCommand { get; }
    public ICommand ViewAllCommand { get; }
    public ICommand OpenCategoryCommand { get; }
}
