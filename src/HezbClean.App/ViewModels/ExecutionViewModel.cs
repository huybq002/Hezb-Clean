namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.Core.Admin;
using HezbClean.Core.Interfaces;
using HezbClean.Core.Models;

public sealed class ExecutionStepRowViewModel : ObservableObject
{
    private StepStatus _status;
    private string? _messageKey;
    private string? _messageText;

    public ExecutionStepRowViewModel(ExecutionStep step)
    {
        ActionId = step.ActionId;
        Title = LocalizationService.T(step.TitleKey);
        SizeText = Formatting.Size(step.Bytes);
        _status = step.Status;
        _messageKey = step.MessageKey;
        _messageText = step.MessageText;
    }

    public string ActionId { get; }
    public string Title { get; }
    public string SizeText { get; }

    public StepStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusBrushKey));
            }
        }
    }

    public string? MessageKey
    {
        get => _messageKey;
        set
        {
            if (SetProperty(ref _messageKey, value))
            {
                OnPropertyChanged(nameof(Message));
            }
        }
    }

    public string? MessageText
    {
        get => _messageText;
        set
        {
            if (SetProperty(ref _messageText, value))
            {
                OnPropertyChanged(nameof(Message));
            }
        }
    }

    public string StatusText => LocalizationService.T($"Exec.{Status}");
    public string Message => !string.IsNullOrWhiteSpace(MessageText)
        ? MessageText!
        : MessageKey is null ? string.Empty : LocalizationService.T(MessageKey);
    public string StatusBrushKey => Status switch
    {
        StepStatus.Done => "GreenBrush",
        StepStatus.Skipped => "AmberBrush",
        StepStatus.Failed => "RedBrush",
        StepStatus.Running => "AccentBrush",
        _ => "TextMutedBrush"
    };
}

public sealed class ExecutionViewModel : ObservableObject
{
    private readonly ICleanupExecutor _executor;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch = new();
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cts;
    private bool _isRunning;
    private bool _isFinished;
    private double _overall;
    private string _durationText = "00:00";
    private string _logText = string.Empty;
    private ExecutionReport? _report;
    private bool _isStopping;

    public ExecutionViewModel(ICleanupExecutor executor)
    {
        _executor = executor;
        Steps = new ObservableCollection<ExecutionStepRowViewModel>();
        CancelCommand = new RelayCommand(Cancel, () => IsRunning);
        ViewReportCommand = new RelayCommand(
            () => { if (_report is not null) Completed?.Invoke(_report); },
            () => _report is not null && IsFinished);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _timer.Tick += (_, _) =>
        {
            if (_stopwatch.IsRunning)
            {
                DurationText = _stopwatch.Elapsed.ToString(@"mm\:ss");
            }
        };
    }

    public event Action<ExecutionReport>? Completed;

    public string Title => LocalizationService.T("Exec.Title");
    public string Subtitle => LocalizationService.T("Exec.Subtitle");
    public ObservableCollection<ExecutionStepRowViewModel> Steps { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (ViewReportCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The user asked to stop; the run is winding down.</summary>
    public bool IsStopping
    {
        get => _isStopping;
        private set => SetProperty(ref _isStopping, value);
    }

    public bool IsFinished
    {
        get => _isFinished;
        private set
        {
            if (SetProperty(ref _isFinished, value))
            {
                (ViewReportCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public double Overall
    {
        get => _overall;
        private set
        {
            if (SetProperty(ref _overall, value))
            {
                OnPropertyChanged(nameof(OverallText));
            }
        }
    }

    public string OverallText => $"{Overall:0}%";

    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }

    public string LogText
    {
        get => _logText;
        private set => SetProperty(ref _logText, value);
    }

    public ICommand CancelCommand { get; }
    public ICommand ViewReportCommand { get; }

    /// <summary>True once a run was started (running or finished): there is something to show.</summary>
    public bool HasSteps => Steps.Count > 0;

    public void Start(CleanupPlan plan)
    {
        // A second run would start in parallel with the first and orphan its progress.
        if (IsRunning)
        {
            return;
        }

        Steps.Clear();
        _report = null;
        _log.Clear();
        LogText = string.Empty;
        Overall = 0;
        IsFinished = false;
        IsStopping = false;
        IsRunning = true;
        _stopwatch.Restart();
        _timer.Start();

        foreach (var action in plan.Actions)
        {
            Steps.Add(new ExecutionStepRowViewModel(
                new ExecutionStep(action.Id, action.TitleKey, action.EstimatedBytes, StepStatus.Pending, null)));
        }

        _cts = new CancellationTokenSource();
        _ = RunAsync(plan, _cts.Token);
    }

    private async Task RunAsync(CleanupPlan plan, CancellationToken cancellationToken)
    {
        var progress = new Progress<ExecutionProgress>(p =>
        {
            Overall = p.Percent;
            if (p.CurrentActionId is null)
            {
                return;
            }

            var row = Steps.FirstOrDefault(s => s.ActionId == p.CurrentActionId);
            if (row is null)
            {
                return;
            }

            var previous = row.Status;
            row.Status = p.Status;

            if (p.SubStep is { } subStep)
            {
                ReportSubStep(row, subStep);
            }

            if (p.Status == StepStatus.Running && previous != StepStatus.Running)
            {
                AppendLog(string.Format(LocalizationService.T("Exec.LogRunning"), row.Title));
            }
            else if (p.Status == StepStatus.Done && previous != StepStatus.Done)
            {
                AppendLog(string.Format(LocalizationService.T("Exec.LogDone"), row.Title));
                row.MessageText = null;
                row.MessageKey = "Exec.DoneMessage";
            }
            else if (p.Status == StepStatus.Skipped && previous != StepStatus.Skipped)
            {
                AppendLog(string.Format(LocalizationService.T("Exec.LogSkipped"), row.Title));
                row.MessageText = null;
                row.MessageKey = "Exec.SkipLockedMessage";
            }
        });

        try
        {
            _report = await _executor.ExecuteAsync(plan, progress, cancellationToken);
            if (_report.Cancelled)
            {
                // Stopped: the report still lists what was cleaned before the stop.
                AppendLog(LocalizationService.T("Exec.Cancelled"));
            }
            else
            {
                Overall = 100;
                AppendLog(LocalizationService.T("Exec.LogFinished"));
            }

            SyncSteps(_report);
        }
        catch (OperationCanceledException)
        {
            AppendLog(LocalizationService.T("Exec.Cancelled"));
            foreach (var step in Steps.Where(s => s.Status is StepStatus.Pending or StepStatus.Running))
            {
                step.Status = StepStatus.Skipped;
            }
        }
        catch (Exception exception)
        {
            // RunAsync is fire-and-forget: an error here would otherwise vanish and the run
            // would look finished. Show it, log it, and mark what did not complete.
            App.LogError(exception);
            AppendLog(string.Format(LocalizationService.T("Exec.LogError"), exception.Message));
            foreach (var step in Steps.Where(s => s.Status is StepStatus.Pending or StepStatus.Running))
            {
                step.Status = StepStatus.Failed;
            }
        }
        finally
        {
            _stopwatch.Stop();
            _timer.Stop();
            IsRunning = false;
            IsFinished = true;
            DurationText = _stopwatch.Elapsed.ToString(@"mm\:ss");
            (ViewReportCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private void Cancel() => RequestStop();

    /// <summary>Stops the run: the executor cancels its steps and the admin helper's child processes.</summary>
    public void RequestStop()
    {
        if (!IsRunning)
        {
            return;
        }

        IsStopping = true;
        _cts?.Cancel();
    }

    /// <summary>
    /// One operation of a multi-operation step (Windows cleanup) started or ended.
    /// Shown under the step and in the log, so a long hidden operation such as
    /// DISM never looks like a hang.
    /// </summary>
    private void ReportSubStep(ExecutionStepRowViewModel row, AdminOperationProgress subStep)
    {
        var name = LocalizationService.T($"Admin.Op.{subStep.Operation}");
        if (!subStep.Finished)
        {
            if (subStep.Percent is { } percent)
            {
                // Live percentage (DISM): refresh the line under the step, no log spam.
                row.MessageText = string.Format(
                    LocalizationService.T("Exec.SubRunningPercent"), name, subStep.Index, subStep.Total, percent);
                return;
            }

            row.MessageText = string.Format(LocalizationService.T("Exec.SubRunning"), name, subStep.Index, subStep.Total);
            AppendLog(string.Format(LocalizationService.T("Exec.LogSubStart"), name));
            return;
        }

        AppendLog(subStep.Success
            ? string.Format(LocalizationService.T("Exec.LogSubDone"), name)
            : string.Format(LocalizationService.T("Exec.LogSubFailed"), name, subStep.Message));
    }

    private void SyncSteps(ExecutionReport report)
    {
        foreach (var step in report.Steps)
        {
            var row = Steps.FirstOrDefault(candidate => candidate.ActionId == step.ActionId);
            if (row is null)
            {
                continue;
            }

            row.Status = step.Status;
            row.MessageKey = step.MessageKey;
            row.MessageText = step.MessageText;
        }
    }

    private void AppendLog(string line)
    {
        _log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
        LogText = _log.ToString();
    }
}
