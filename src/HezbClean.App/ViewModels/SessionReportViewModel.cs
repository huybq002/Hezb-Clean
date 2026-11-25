namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Booster.Core.Sessions;
using HezbClean.Booster.Hosting;

public sealed class SessionRowViewModel
{
    public SessionRowViewModel(SessionRecord record)
    {
        Record = record;
        Title = string.IsNullOrEmpty(record.Title) ? LocalizationService.T("Report.Manual") : record.Title;
        When = record.Start.LocalDateTime.ToString("dd/MM/yyyy HH:mm");
        Duration = record.Duration.TotalHours >= 1
            ? record.Duration.ToString(@"h\:mm\:ss")
            : record.Duration.ToString(@"mm\:ss");
        var s = record.Summary;
        CpuText = string.Format(LocalizationService.T("Report.CpuValue"), s.CpuAvg.ToString("0"), s.CpuMax.ToString("0"));
        RamText = string.Format(LocalizationService.T("Report.RamValue"), s.RamUsedAvg.ToString("0"), s.RamUsedMax.ToString("0"));
        PingText = s.GatewayAvgMs is { } g
            ? string.Format(LocalizationService.T("Report.PingValue"), g.ToString("0"),
                (s.GatewayJitterMs ?? 0).ToString("0"), s.TargetLossPercent.ToString("0"))
            : LocalizationService.T("Report.NoPing");
        Cpu = record.Samples.Select(x => x.CpuPercent).ToList();
        Ram = record.Samples.Select(x => x.RamUsedPercent).ToList();
        Ping = record.Samples.Select(x => x.GatewayMs ?? 0).ToList();
        PingMax = Math.Max(50, Ping.DefaultIfEmpty(0).Max());
        Verdicts = record.Verdicts.Select(v => LocalizationService.T("Verdict." + v)).ToList();
    }

    public SessionRecord Record { get; }
    public string Title { get; }
    public string When { get; }
    public string Duration { get; }
    public string CpuText { get; }
    public string RamText { get; }
    public string PingText { get; }
    public IReadOnlyList<double> Cpu { get; }
    public IReadOnlyList<double> Ram { get; }
    public IReadOnlyList<double> Ping { get; }
    public double PingMax { get; }
    public IReadOnlyList<string> Verdicts { get; }
}

/// <summary>"Report" tab: the last boost sessions, each with charts and plain-language verdicts.</summary>
public sealed class SessionReportViewModel : ObservableObject
{
    private readonly BoosterHost _host;
    private bool _isLoading;

    public SessionReportViewModel(BoosterHost host)
    {
        _host = host;
        Sessions = new ObservableCollection<SessionRowViewModel>();
        ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !_isLoading);
        ClearCommand = new AsyncRelayCommand(ClearAsync, () => !_isLoading && Sessions.Count > 0);
    }

    public ObservableCollection<SessionRowViewModel> Sessions { get; }
    public ICommand ReloadCommand { get; }
    public ICommand ClearCommand { get; }
    public bool HasSessions => Sessions.Count > 0;

    public async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            var records = await Task.Run(() => _host.Sessions.Load()).ConfigureAwait(true);
            Sessions.Clear();
            foreach (var record in records)
            {
                Sessions.Add(new SessionRowViewModel(record));
            }
        }
        finally
        {
            _isLoading = false;
            OnPropertyChanged(nameof(HasSessions));
            (ReloadCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (ClearCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private async Task ClearAsync()
    {
        await Task.Run(() => _host.Sessions.Clear()).ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
    }
}
