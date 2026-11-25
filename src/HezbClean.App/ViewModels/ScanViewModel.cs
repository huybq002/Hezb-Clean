namespace HezbClean.App.ViewModels;

using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.Core.Interfaces;
using HezbClean.Core.Models;

public sealed class ScanViewModel : ObservableObject
{
    private readonly IScanService _scanService;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch = new();
    private CancellationTokenSource? _cts;
    private bool _isScanning;
    private bool _isComplete;
    private bool _fullScan = true;
    private double _progress;
    private string _phaseText;
    private string _currentPath = string.Empty;
    private string _filesText = string.Empty;
    private string _bytesText = string.Empty;
    private string _elapsedText = "00:00";
    private string _percentText = "0%";
    private string _drive = "C:";
    private string _driveLabel = string.Empty;

    public ScanViewModel(IScanService scanService)
    {
        _scanService = scanService;
        _phaseText = LocalizationService.T("Scan.IdlePhase");
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsScanning);
        CancelCommand = new RelayCommand(Cancel, () => IsScanning);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            if (_stopwatch.IsRunning)
            {
                ElapsedText = _stopwatch.Elapsed.ToString(@"mm\:ss");
            }
        };
    }

    public event Action<ScanResult>? Completed;

    public string Title => LocalizationService.T("Scan.Title");
    public string Subtitle => LocalizationService.T("Scan.Subtitle");

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(StatusText));
                (StartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsComplete
    {
        get => _isComplete;
        private set
        {
            if (SetProperty(ref _isComplete, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public bool IsIdle => !IsScanning && !IsComplete;

    public bool FullScan
    {
        get => _fullScan;
        set => SetProperty(ref _fullScan, value);
    }

    public double Progress
    {
        get => _progress;
        private set
        {
            if (SetProperty(ref _progress, value))
            {
                OnPropertyChanged(nameof(ProgressFraction));
            }
        }
    }

    public string PhaseText
    {
        get => _phaseText;
        private set => SetProperty(ref _phaseText, value);
    }

    /// <summary>Progress as 0..1 for the gauge arc.</summary>
    public double ProgressFraction => Math.Clamp(_progress / 100, 0, 1);

    public string CurrentPath
    {
        get => _currentPath;
        private set
        {
            if (SetProperty(ref _currentPath, value))
            {
                OnPropertyChanged(nameof(CurrentName));
            }
        }
    }

    /// <summary>Last segment of the path being read: short enough for a badge.</summary>
    public string CurrentName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_currentPath))
            {
                return "—";
            }

            var trimmed = _currentPath.TrimEnd('\\', '/');
            var name = System.IO.Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
    }

    public string FilesText
    {
        get => _filesText;
        private set => SetProperty(ref _filesText, value);
    }

    public string BytesText
    {
        get => _bytesText;
        private set => SetProperty(ref _bytesText, value);
    }

    public string ElapsedText
    {
        get => _elapsedText;
        private set => SetProperty(ref _elapsedText, value);
    }

    public string PercentText
    {
        get => _percentText;
        private set => SetProperty(ref _percentText, value);
    }

    public string DriveLabel
    {
        get => _driveLabel;
        private set => SetProperty(ref _driveLabel, value);
    }

    public string StatusText => IsScanning
        ? LocalizationService.T("Scan.StatusScanning")
        : IsComplete
            ? LocalizationService.T("Scan.StatusDone")
            : LocalizationService.T("Scan.StatusIdle");

    public ICommand StartCommand { get; }
    public ICommand CancelCommand { get; }

    public void BeginScan(string drive = "C:")
    {
        if (IsScanning)
        {
            return;
        }

        _drive = string.IsNullOrWhiteSpace(drive) ? "C:" : drive;
        DriveLabel = string.Format(LocalizationService.T("Scan.DriveLabel"), _drive);
        StartCommand.Execute(null);
    }

    public void ResetDisplay()
    {
        if (IsScanning)
        {
            return;
        }

        _cts?.Cancel();
        _stopwatch.Stop();
        _timer.Stop();
        Progress = 0;
        PercentText = "0%";
        PhaseText = LocalizationService.T("Scan.IdlePhase");
        CurrentPath = string.Empty;
        BytesText = Formatting.Size(0);
        FilesText = string.Format(LocalizationService.T("Scan.FilesValue"), 0);
        ElapsedText = "00:00";
        IsComplete = false;
    }

    private async Task StartAsync()
    {
        if (IsScanning)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        IsComplete = false;
        IsScanning = true;
        Progress = 0;
        PercentText = "0%";
        PhaseText = LocalizationService.T("Scan.PhasePreparing");
        BytesText = Formatting.Size(0);
        FilesText = string.Format(LocalizationService.T("Scan.FilesValue"), 0);
        CurrentPath = string.Empty;
        _stopwatch.Restart();
        _timer.Start();

        var progress = new Progress<ScanProgress>(p =>
        {
            Progress = p.Percent;
            PercentText = $"{p.Percent:0}%";
            PhaseText = LocalizationService.T(p.PhaseKey);
            CurrentPath = p.CurrentPath;
            BytesText = Formatting.Size(p.BytesScanned);
            FilesText = string.Format(LocalizationService.T("Scan.FilesValue"), Formatting.Count(p.FilesScanned));
        });

        try
        {
            var result = await _scanService.ScanAsync(_drive, FullScan, progress, _cts.Token);
            Progress = 100;
            PercentText = "100%";
            PhaseText = LocalizationService.T("Scan.PhaseAggregating");
            IsComplete = true;
            Completed?.Invoke(result);
        }
        catch (OperationCanceledException)
        {
            PhaseText = LocalizationService.T("Scan.Cancelled");
            IsComplete = false;
        }
        finally
        {
            _stopwatch.Stop();
            _timer.Stop();
            IsScanning = false;
        }
    }

    private void Cancel()
    {
        _cts?.Cancel();
    }
}
