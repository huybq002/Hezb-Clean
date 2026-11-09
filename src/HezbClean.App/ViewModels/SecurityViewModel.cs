namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.Core.Security;

public sealed class ThreatRowViewModel : ObservableObject
{
    private bool _isSelected;
    private string? _resultText;
    private bool? _removed;

    public ThreatRowViewModel(ThreatItem threat)
    {
        Threat = threat;
        SeverityText = LocalizationService.T($"Sec.Severity.{threat.Severity}");
        SourceText = LocalizationService.T($"Sec.Source.{threat.Source}");
        ReasonText = LocalizationService.T(threat.ReasonKey);
        BlockedText = threat.BlockedReasonKey is null ? null : LocalizationService.T(threat.BlockedReasonKey);
    }

    public event Action? SelectionChanged;

    public ThreatItem Threat { get; }
    public string Name => Threat.Name;
    public string Path => Threat.Path;
    public string? Detail => Threat.Detail;
    public ThreatSeverity Severity => Threat.Severity;
    public string SeverityText { get; }
    public string SourceText { get; }
    public string ReasonText { get; }
    public string? BlockedText { get; }
    public bool CanSelect => Threat.CanRemove && _removed != true;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !CanSelect)
            {
                return;
            }

            if (SetProperty(ref _isSelected, value))
            {
                SelectionChanged?.Invoke();
            }
        }
    }

    /// <summary>Null before removal, true/false after.</summary>
    public bool? Removed
    {
        get => _removed;
        private set
        {
            if (SetProperty(ref _removed, value))
            {
                OnPropertyChanged(nameof(CanSelect));
            }
        }
    }

    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public void ApplyResult(ThreatRemovalResult result)
    {
        IsSelected = false;
        Removed = result.Success;
        ResultText = result.Success
            ? LocalizationService.T("Sec.Removed")
            : string.Format(LocalizationService.T("Sec.RemoveFailed"), LocalizeError(result.Error));
    }

    private static string LocalizeError(string? error)
        => error is not null && error.StartsWith("Sec.", StringComparison.Ordinal)
            ? LocalizationService.T(error)
            : error ?? string.Empty;
}

public sealed class SecurityViewModel : ObservableObject
{
    private readonly SecurityScanService _scanService;
    private readonly ThreatRemover _remover;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch = new();
    private CancellationTokenSource? _cts;
    private bool _isScanning;
    private bool _isRemoving;
    private bool _hasResult;
    private bool _isIndeterminate;
    private string _phaseText;
    private string _currentPath = string.Empty;
    private string _elapsedText = "00:00";
    private string? _defenderNotice;
    private string _summaryText = string.Empty;
    private SecurityScanMode _mode = SecurityScanMode.Quick;
    private string _customPath = string.Empty;

    public SecurityViewModel(SecurityScanService scanService, ThreatRemover remover)
    {
        _scanService = scanService;
        _remover = remover;
        _phaseText = LocalizationService.T("Sec.Idle");
        Threats = new ObservableCollection<ThreatRowViewModel>();

        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsBusy && CanStartMode);
        BrowseCommand = new RelayCommand(Browse, () => !IsBusy);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
        RemoveCommand = new AsyncRelayCommand(RemoveSelectedAsync, () => !IsBusy && SelectedCount > 0);
        SelectAllCommand = new RelayCommand(() => SetAll(true), () => !IsBusy);
        ClearSelectionCommand = new RelayCommand(() => SetAll(false), () => !IsBusy);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => ElapsedText = FormatElapsed(_stopwatch.Elapsed);
    }

    public string Title => LocalizationService.T("Sec.Title");
    public string Subtitle => LocalizationService.T("Sec.Subtitle");

    public ObservableCollection<ThreatRowViewModel> Threats { get; }

    public ICommand StartCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>Quick by default: minutes instead of the hours a full scan can take.</summary>
    public SecurityScanMode Mode
    {
        get => _mode;
        set
        {
            if (SetProperty(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsCustomMode));
                OnPropertyChanged(nameof(ModeHint));
                RefreshCommands();
            }
        }
    }

    public bool IsCustomMode => Mode == SecurityScanMode.Custom;

    public string ModeHint => LocalizationService.T($"Sec.ModeHint.{Mode}");

    public string CustomPath
    {
        get => _customPath;
        set
        {
            if (SetProperty(ref _customPath, value))
            {
                RefreshCommands();
            }
        }
    }

    private bool CanStartMode
    {
        get
        {
            if (Mode != SecurityScanMode.Custom)
            {
                return true;
            }

            var path = CustomPath.Trim();
            return path.Length > 0 &&
                   System.IO.Path.IsPathFullyQualified(path) &&
                   (System.IO.Directory.Exists(path) || System.IO.File.Exists(path));
        }
    }
    public ICommand RemoveCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsRemoving
    {
        get => _isRemoving;
        private set
        {
            if (SetProperty(ref _isRemoving, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsBusy => IsScanning || IsRemoving;

    public bool HasResult
    {
        get => _hasResult;
        private set
        {
            if (SetProperty(ref _hasResult, value))
            {
                OnPropertyChanged(nameof(EmptyText));
            }
        }
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => SetProperty(ref _isIndeterminate, value);
    }

    public string PhaseText
    {
        get => _phaseText;
        private set => SetProperty(ref _phaseText, value);
    }

    public string CurrentPath
    {
        get => _currentPath;
        private set => SetProperty(ref _currentPath, value);
    }

    public string ElapsedText
    {
        get => _elapsedText;
        private set => SetProperty(ref _elapsedText, value);
    }

    public string? DefenderNotice
    {
        get => _defenderNotice;
        private set => SetProperty(ref _defenderNotice, value);
    }

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string EmptyText => HasResult ? LocalizationService.T("Sec.NoThreats") : LocalizationService.T("Sec.NotScanned");

    public int SelectedCount => Threats.Count(row => row.IsSelected);

    public string SelectedText => string.Format(LocalizationService.T("Sec.SelectedValue"), SelectedCount);

    private async Task StartAsync()
    {
        if (IsBusy)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        Threats.Clear();
        HasResult = false;
        DefenderNotice = null;
        SummaryText = string.Empty;
        CurrentPath = string.Empty;
        IsIndeterminate = true;
        PhaseText = LocalizationService.T("Sec.PhaseAutoruns");
        IsScanning = true;
        _stopwatch.Restart();
        ElapsedText = "00:00";
        _timer.Start();
        OnSelectionChanged();

        // Path updates arrive for every folder swept; the binding only needs
        // the latest one, so drop reports that arrive faster than ~10/s.
        var lastPathUpdate = Stopwatch.StartNew();
        var progress = new Progress<SecurityProgress>(p =>
        {
            PhaseText = LocalizationService.T(p.PhaseKey);
            if (lastPathUpdate.ElapsedMilliseconds >= 100 || string.IsNullOrEmpty(p.CurrentPath))
            {
                CurrentPath = p.CurrentPath;
                lastPathUpdate.Restart();
            }
        });

        try
        {
            var result = await _scanService.ScanAsync(
                new SecurityScanRequest(Mode, Mode == SecurityScanMode.Custom ? CustomPath.Trim() : null),
                progress,
                _cts.Token);
            foreach (var threat in result.Threats)
            {
                var row = new ThreatRowViewModel(threat);
                row.SelectionChanged += OnSelectionChanged;
                Threats.Add(row);
            }

            DefenderNotice = result.Defender.MessageKey is null
                ? null
                : LocalizationService.T(result.Defender.MessageKey) +
                  (string.IsNullOrWhiteSpace(result.Defender.Detail) ? string.Empty : $" ({result.Defender.Detail})");
            SummaryText = string.Format(
                LocalizationService.T("Sec.SummaryValue"),
                result.Threats.Count,
                result.Threats.Count(threat => threat.Source == ThreatSource.Defender),
                result.Threats.Count(threat => threat.Source == ThreatSource.Heuristic));
            PhaseText = LocalizationService.T("Sec.Done");
            HasResult = true;
        }
        catch (OperationCanceledException)
        {
            PhaseText = LocalizationService.T("Sec.Cancelled");
        }
        catch (Exception exception)
        {
            PhaseText = LocalizationService.T("Sec.Failed");
            DefenderNotice = exception.Message;
        }
        finally
        {
            _stopwatch.Stop();
            _timer.Stop();
            ElapsedText = FormatElapsed(_stopwatch.Elapsed);
            CurrentPath = string.Empty;
            IsIndeterminate = false;
            IsScanning = false;
            OnSelectionChanged();
        }
    }

    private async Task RemoveSelectedAsync()
    {
        var selected = Threats.Where(row => row.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        // Deletion is permanent: the user must confirm the exact count.
        var confirmed = MessageBox.Show(
            string.Format(LocalizationService.T("Sec.ConfirmDelete"), selected.Count),
            LocalizationService.T("Sec.ConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

        if (!confirmed)
        {
            return;
        }

        IsRemoving = true;
        PhaseText = LocalizationService.T("Sec.Removing");
        try
        {
            var results = await _remover.RemoveAsync(selected.Select(row => row.Threat).ToList(), CancellationToken.None);
            var rows = selected.ToDictionary(row => row.Threat);
            foreach (var result in results)
            {
                if (rows.TryGetValue(result.Threat, out var row))
                {
                    row.ApplyResult(result);
                }
            }

            PhaseText = string.Format(
                LocalizationService.T("Sec.RemoveSummary"),
                results.Count(result => result.Success),
                results.Count(result => !result.Success));
        }
        catch (Exception exception)
        {
            PhaseText = LocalizationService.T("Sec.Failed");
            DefenderNotice = exception.Message;
        }
        finally
        {
            IsRemoving = false;
            OnSelectionChanged();
        }
    }

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = LocalizationService.T("Sec.ChooseFolder"),
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            CustomPath = dialog.FolderName;
        }
    }

    private void SetAll(bool selected)
    {
        foreach (var row in Threats)
        {
            row.IsSelected = selected && row.CanSelect;
        }

        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(IsBusy));
        (StartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (BrowseCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RemoveCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (SelectAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ClearSelectionCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private static string FormatElapsed(TimeSpan elapsed)
        => elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");
}
