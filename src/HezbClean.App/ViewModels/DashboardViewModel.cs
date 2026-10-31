namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Core.Models;
using HezbClean.Core.Sample;

public sealed class DashboardViewModel : ObservableObject
{
    private DriveOptionViewModel _selectedDrive;
    private long _recoverableBytes;
    private string _lastScanText;

    public DashboardViewModel()
    {
        Drives = new ObservableCollection<DriveOptionViewModel>(DriveOptionViewModel.Load());
        _selectedDrive = Drives.FirstOrDefault(d => d.Name.Equals("C:", StringComparison.OrdinalIgnoreCase)) ?? Drives[0];
        _lastScanText = LocalizationService.T("Dash.LastScanValue");

        var categories = DemoData.CreateCategories();
        _recoverableBytes = categories.Where(c => c.Safety != SafetyLevel.Keep).Sum(c => c.SizeBytes);

        var quickWins = categories
            .Where(c => c.Safety != SafetyLevel.Keep)
            .OrderByDescending(c => c.SizeBytes)
            .Take(4)
            .Select(c => new QuickWinViewModel(c))
            .ToList();

        QuickWins = new ObservableCollection<QuickWinViewModel>(quickWins);

        ScanNowCommand = new RelayCommand(() => ScanRequested?.Invoke());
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
            }
        }
    }

    public string DriveLabel => SelectedDrive.Label;
    public string FreeText => Formatting.Size(SelectedDrive.FreeBytes);
    public string TotalText => Formatting.Size(SelectedDrive.TotalBytes);
    public string UsedText => Formatting.Size(SelectedDrive.UsedBytes);
    public double UsedPercent => Math.Round(SelectedDrive.UsedPercent, 1);
    public string UsedPercentText => $"{UsedPercent:0.#}%";
    public string RecoverableText => Formatting.Size(_recoverableBytes);
    public string LastScanText => _lastScanText;

    public void UpdateFromScan(ScanResult result)
    {
        _recoverableBytes = result.Categories
            .Where(category => category.Safety != SafetyLevel.Keep)
            .Sum(category => category.SizeBytes);

        QuickWins.Clear();
        foreach (var category in result.Categories
                     .Where(category => category.Safety != SafetyLevel.Keep)
                     .OrderByDescending(category => category.SizeBytes)
                     .Take(4))
        {
            QuickWins.Add(new QuickWinViewModel(category));
        }

        _lastScanText = string.Format(LocalizationService.T("Dash.LastScanAt"), result.FinishedAt.ToString("HH:mm"));
        OnPropertyChanged(nameof(RecoverableText));
        OnPropertyChanged(nameof(LastScanText));
    }

    public ICommand ScanNowCommand { get; }
    public ICommand ViewAllCommand { get; }
    public ICommand OpenCategoryCommand { get; }
}
