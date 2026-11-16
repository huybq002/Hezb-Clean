namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.App.Services;
using HezbClean.Core.LinkGuard;
using HezbClean.Core.Models;

public enum LinkGuardState
{
    Off,
    NeedsWindowsChoice,
    On
}

public sealed record LinkHistoryRow(string Time, string Url, LinkRisk Risk, string RiskText, string ActionText);

public sealed record LinkReasonRow(string Text, LinkRisk Level);

public sealed class LinkGuardViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private LinkGuardState _state;
    private BrowserInfo? _selectedBrowser;
    private string _blocklistText = string.Empty;
    private bool _isUpdating;
    private string _testUrl = string.Empty;
    private LinkVerdict? _testVerdict;
    private string _message = string.Empty;
    private Blocklist _blocklist = Blocklist.Empty;

    public LinkGuardViewModel(SettingsService settingsService, AppSettings settings)
    {
        _settingsService = settingsService;
        _settings = settings;

        Browsers = new ObservableCollection<BrowserInfo>();
        History = new ObservableCollection<LinkHistoryRow>();
        TestReasons = new ObservableCollection<LinkReasonRow>();

        EnableCommand = new RelayCommand(Enable);
        DisableCommand = new RelayCommand(Disable, () => State != LinkGuardState.Off);
        OpenWindowsSettingsCommand = new RelayCommand(BrowserIntegration.OpenDefaultAppsSettings);
        RefreshCommand = new RelayCommand(Refresh);
        UpdateBlocklistCommand = new AsyncRelayCommand(UpdateBlocklistAsync, () => !IsUpdating);
        TestCommand = new RelayCommand(Test, () => !string.IsNullOrWhiteSpace(TestUrl));

        Refresh();
    }

    public string Title => LocalizationService.T("LinkGuard.Title");
    public string Subtitle => LocalizationService.T("LinkGuard.Subtitle");

    public ObservableCollection<BrowserInfo> Browsers { get; }
    public ObservableCollection<LinkHistoryRow> History { get; }
    public ObservableCollection<LinkReasonRow> TestReasons { get; }

    public ICommand EnableCommand { get; }
    public ICommand DisableCommand { get; }
    public ICommand OpenWindowsSettingsCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand UpdateBlocklistCommand { get; }
    public ICommand TestCommand { get; }

    public LinkGuardState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StateTitle));
                OnPropertyChanged(nameof(StateBody));
                OnPropertyChanged(nameof(IsOn));
                OnPropertyChanged(nameof(IsOff));
                OnPropertyChanged(nameof(NeedsWindowsChoice));
                (DisableCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsOn => State == LinkGuardState.On;
    public bool IsOff => State == LinkGuardState.Off;
    public bool NeedsWindowsChoice => State == LinkGuardState.NeedsWindowsChoice;
    public string StateTitle => LocalizationService.T($"LinkGuard.State.{State}");
    public string StateBody => LocalizationService.T($"LinkGuard.StateBody.{State}");

    public BrowserInfo? SelectedBrowser
    {
        get => _selectedBrowser;
        set
        {
            if (SetProperty(ref _selectedBrowser, value) && value is not null &&
                !value.Key.Equals(_settings.LinkGuardBrowser, StringComparison.OrdinalIgnoreCase))
            {
                _settings.LinkGuardBrowser = value.Key;
                Save();
            }
        }
    }

    public string BlocklistText
    {
        get => _blocklistText;
        private set => SetProperty(ref _blocklistText, value);
    }

    public bool IsUpdating
    {
        get => _isUpdating;
        private set
        {
            if (SetProperty(ref _isUpdating, value))
            {
                (UpdateBlocklistCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public string TestUrl
    {
        get => _testUrl;
        set
        {
            if (SetProperty(ref _testUrl, value))
            {
                (TestCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public LinkVerdict? TestVerdict
    {
        get => _testVerdict;
        private set
        {
            if (SetProperty(ref _testVerdict, value))
            {
                OnPropertyChanged(nameof(HasTestVerdict));
                OnPropertyChanged(nameof(TestRiskText));
                OnPropertyChanged(nameof(TestRisk));
            }
        }
    }

    public bool HasTestVerdict => TestVerdict is not null;
    public string TestRiskText => TestVerdict is null ? string.Empty : LinkGuardText.Risk(TestVerdict.Risk);
    public LinkRisk TestRisk => TestVerdict?.Risk ?? LinkRisk.Safe;

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>Re-reads registration state, browsers, blocklist status and history.</summary>
    public void Refresh()
    {
        State = !BrowserIntegration.IsRegistered()
            ? LinkGuardState.Off
            : BrowserIntegration.IsDefaultBrowser() ? LinkGuardState.On : LinkGuardState.NeedsWindowsChoice;

        Browsers.Clear();
        foreach (var browser in BrowserIntegration.InstalledBrowsers())
        {
            Browsers.Add(browser);
        }

        _selectedBrowser = BrowserIntegration.ResolveForwardBrowser(_settings.LinkGuardBrowser) is { } resolved
            ? Browsers.FirstOrDefault(browser => browser.Key == resolved.Key)
            : null;
        OnPropertyChanged(nameof(SelectedBrowser));

        _blocklist = Blocklist.Load();
        UpdateBlocklistText();

        History.Clear();
        foreach (var entry in LinkGuardLog.ReadRecent(15))
        {
            History.Add(new LinkHistoryRow(
                entry.Time.ToLocalTime().ToString("dd/MM HH:mm"),
                entry.Url,
                entry.Risk,
                LinkGuardText.Risk(entry.Risk),
                LocalizationService.T($"LinkGuard.Action.{entry.Action}")));
        }
    }

    /// <summary>Downloads the lists in the background when they are older than <paramref name="maxAge"/>.</summary>
    public async Task UpdateBlocklistIfStaleAsync(TimeSpan maxAge)
    {
        // Respects the one-attempt-per-hour backoff shared with the launcher; the
        // "Update now" button bypasses it.
        if (BlocklistRefresher.IsDue(_blocklist, maxAge) && !IsUpdating)
        {
            await UpdateBlocklistAsync();
        }
    }

    private void Enable()
    {
        // Remember where links open today, before the user switches to HezbClean.
        if (string.IsNullOrWhiteSpace(_settings.LinkGuardBrowser) &&
            BrowserIntegration.CurrentDefaultBrowser() is { } current)
        {
            _settings.LinkGuardBrowser = current.Key;
            Save();
        }

        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            Message = LocalizationService.T("LinkGuard.EnableFailed");
            return;
        }

        try
        {
            BrowserIntegration.Register(exe);
            BrowserIntegration.OpenDefaultAppsSettings();
            Message = LocalizationService.T("LinkGuard.ChooseInWindows");
        }
        catch (Exception exception)
        {
            Message = LocalizationService.T("LinkGuard.EnableFailed") + " " + exception.Message;
        }

        Refresh();
        _ = UpdateBlocklistIfStaleAsync(TimeSpan.FromHours(12));
    }

    private void Disable()
    {
        try
        {
            BrowserIntegration.Unregister();
            Message = LocalizationService.T("LinkGuard.Disabled");
        }
        catch (Exception exception)
        {
            Message = exception.Message;
        }

        Refresh();
    }

    private async Task UpdateBlocklistAsync()
    {
        IsUpdating = true;
        BlocklistText = LocalizationService.T("LinkGuard.Updating");
        try
        {
            using var client = Blocklist.CreateHttpClient();
            var (_, error) = await Task.Run(() => Blocklist.UpdateAsync(client, CancellationToken.None));
            _blocklist = await Task.Run(Blocklist.Load);
            Message = error is null ? string.Empty : LocalizationService.T("LinkGuard.UpdateFailed") + " " + error;
        }
        catch (Exception exception)
        {
            Message = LocalizationService.T("LinkGuard.UpdateFailed") + " " + exception.Message;
        }
        finally
        {
            IsUpdating = false;
            UpdateBlocklistText();
        }
    }

    private void Test()
    {
        var input = TestUrl.Trim();
        if (!input.Contains("://", StringComparison.Ordinal) && !input.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            input = "https://" + input;
        }

        TestVerdict = UrlRiskAnalyzer.Analyze(input, _blocklist);
        TestReasons.Clear();
        foreach (var reason in TestVerdict.Reasons)
        {
            TestReasons.Add(new LinkReasonRow(LinkGuardText.Reason(reason), reason.Level));
        }

        if (TestVerdict.Reasons.Count == 0)
        {
            TestReasons.Add(new LinkReasonRow(LocalizationService.T("LinkGuard.NoIssues"), LinkRisk.Safe));
        }
    }

    private void UpdateBlocklistText()
    {
        BlocklistText = _blocklist.UpdatedUtc is null
            ? LocalizationService.T("LinkGuard.BlocklistNever")
            : string.Format(
                LocalizationService.T("LinkGuard.BlocklistValue"),
                _blocklist.HostCount.ToString("N0"),
                _blocklist.UpdatedUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
    }

    private void Save()
    {
        try
        {
            _settingsService.Save(_settings);
        }
        catch
        {
            // a locked settings file must not break the page
        }
    }
}
