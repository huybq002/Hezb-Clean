namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.Core.Models;

public sealed class ReportRowViewModel
{
    public ReportRowViewModel(ExecutionStep step)
    {
        Title = LocalizationService.T(step.TitleKey);
        SizeText = Formatting.Size(step.Bytes);
        StatusText = LocalizationService.T($"Exec.{step.Status}");
        Status = step.Status;
        Message = !string.IsNullOrWhiteSpace(step.MessageText)
            ? step.MessageText!
            : step.MessageKey is null ? string.Empty : LocalizationService.T(step.MessageKey);
    }

    public string Title { get; }
    public string SizeText { get; }
    public string StatusText { get; }
    public string Message { get; }
    public StepStatus Status { get; }
}

public sealed class ReportViewModel : ObservableObject
{
    private readonly ReportExporter _exporter;
    private ExecutionReport? _report;
    private bool _hasReport;
    private string _statusMessage = string.Empty;

    public ReportViewModel(ReportExporter exporter)
    {
        _exporter = exporter;
        Rows = new ObservableCollection<ReportRowViewModel>();
        ExportCsvCommand = new RelayCommand(() => Export("csv"));
        ExportJsonCommand = new RelayCommand(() => Export("json"));
        ExportHtmlCommand = new RelayCommand(() => Export("html"));
        RescanCommand = new RelayCommand(() => RescanRequested?.Invoke());
    }

    public event Action? RescanRequested;

    public string Title => LocalizationService.T("Report.Title");
    public string Subtitle => LocalizationService.T("Report.Subtitle");
    public ObservableCollection<ReportRowViewModel> Rows { get; }

    public string FreedText { get; private set; } = "—";
    public string ActionsText { get; private set; } = "—";
    public string SkippedText { get; private set; } = "—";
    public string DurationText { get; private set; } = "—";
    public string ActionsValueText { get; private set; } = "0";

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsPreview { get; private set; }

    public bool HasReport => _hasReport;

    public ICommand ExportCsvCommand { get; }
    public ICommand ExportJsonCommand { get; }
    public ICommand ExportHtmlCommand { get; }
    public ICommand RescanCommand { get; }

    public void Load(ExecutionReport report, bool isPreview = false)
    {
        _report = report;
        IsPreview = isPreview;
        _hasReport = true;
        OnPropertyChanged(nameof(HasReport));
        Rows.Clear();
        foreach (var step in report.Steps)
        {
            Rows.Add(new ReportRowViewModel(step));
        }

        FreedText = Formatting.Size(report.FreedBytes);
        ActionsText = report.ActionsDone.ToString();
        ActionsValueText = report.ActionsDone.ToString();
        SkippedText = report.ActionsSkipped.ToString();
        DurationText = $"{report.Duration.TotalSeconds:0}s";
        StatusMessage = report.Cancelled ? LocalizationService.T("Report.StoppedNote") : string.Empty;

        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(ActionsText));
        OnPropertyChanged(nameof(ActionsValueText));
        OnPropertyChanged(nameof(SkippedText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(IsPreview));
    }

    private void Export(string kind)
    {
        if (_report is null)
        {
            return;
        }

        try
        {
            var path = kind switch
            {
                "csv" => _exporter.ExportCsv(_report),
                "json" => _exporter.ExportJson(_report),
                _ => _exporter.ExportHtml(_report)
            };

            StatusMessage = string.Format(LocalizationService.T("Report.SavedTo"), path);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }
}
