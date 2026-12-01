namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using HezbClean.App.Infrastructure;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Engine;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Hosting;

public enum BoosterTab
{
    Boost,
    Tweaks,
    Games,
    Startup,
    Report
}

public sealed class BoosterTweakRowViewModel : ObservableObject
{
    private readonly BoosterViewModel _owner;
    private bool _isOn;
    private string _status = string.Empty;
    private bool _applied;

    public BoosterTweakRowViewModel(BoosterViewModel owner, TweakInfo info, bool isOn, bool applicable)
    {
        _owner = owner;
        Info = info;
        _isOn = isOn;
        Applicable = applicable;
        Title = LocalizationService.T($"Tweak.{info.Id}.Title");
        Description = LocalizationService.T($"Tweak.{info.Id}.Desc");
        var scope = LocalizationService.T(info.Scope == TweakScope.Session ? "Booster.ScopeSession" : "Booster.ScopePersistent");
        var risk = LocalizationService.T($"Booster.Risk.{info.Risk}");
        MetaText = $"{scope}  ·  {risk}";
    }

    public TweakInfo Info { get; }
    public string Id => Info.Id;
    public string Title { get; }
    public string Description { get; }
    public string MetaText { get; }
    public bool Applicable { get; }
    public string NotApplicableText => LocalizationService.T("Booster.NotApplicable");

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (SetProperty(ref _isOn, value))
            {
                _owner.OnTweakToggled(this);
            }
        }
    }

    public bool IsApplied
    {
        get => _applied;
        private set => SetProperty(ref _applied, value);
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrEmpty(_status);

    public void SetStatus(TweakStatus? status)
    {
        IsApplied = status?.Applied ?? false;
        Status = status switch
        {
            null => string.Empty,
            { Error: { Length: > 0 } error } => error,
            { Applied: true } => LocalizationService.T("Booster.Applied"),
            _ => string.Empty
        };
    }
}

/// <summary>Disk warnings (game on HDD, drive nearly full) as one line of text.</summary>
public static class GameWarningText
{
    public static string Build(IEnumerable<GameWarning> warnings) => string.Join("  ", warnings.Select(w => w.Kind switch
    {
        GameWarningKind.OnHdd => string.Format(LocalizationService.T("Games.Warn.OnHdd"), w.Drive),
        _ => string.Format(LocalizationService.T("Games.Warn.DriveFull"), w.Drive, w.FreePercent.ToString("0")),
    }));
}

public sealed class BoosterSuggestionRowViewModel
{
    public BoosterSuggestionRowViewModel(GameSuggestion suggestion, ICommand addCommand)
    {
        Suggestion = suggestion;
        Name = suggestion.Game.Name;
        Path = suggestion.Game.ExePath;
        Source = suggestion.Game.Source;
        WarningText = GameWarningText.Build(suggestion.Warnings);
        AddCommand = addCommand;
    }

    public GameSuggestion Suggestion { get; }
    public string Name { get; }
    public string Path { get; }
    public string Source { get; }
    public string WarningText { get; }
    public bool HasWarning => WarningText.Length > 0;
    public ICommand AddCommand { get; }
}

public sealed class BoosterGameRowViewModel : ObservableObject
{
    private string _warningText = string.Empty;

    public BoosterGameRowViewModel(GameEntry game, ICommand removeCommand)
    {
        Game = game;
        Name = game.DisplayName;
        Path = game.ExePath;
        RemoveCommand = removeCommand;
    }

    public string WarningText
    {
        get => _warningText;
        set
        {
            if (SetProperty(ref _warningText, value))
            {
                OnPropertyChanged(nameof(HasWarning));
            }
        }
    }

    public bool HasWarning => _warningText.Length > 0;

    public GameEntry Game { get; }
    public string Name { get; }
    public string Path { get; }
    public ICommand RemoveCommand { get; }
}

public sealed class BoosterViewModel : ObservableObject
{
    private readonly BoosterHost _host;
    private readonly Dispatcher _ui = Application.Current?.Dispatcher
        ?? throw new InvalidOperationException("Booster needs a running WPF application");
    private bool _isReady;
    private bool _isBusy;
    private EngineState _state = EngineState.Idle;
    private bool _manual;
    private string _gameNames = string.Empty;
    private string _hardwareText = string.Empty;
    private string _message = string.Empty;
    private string? _oemWarning;
    private ThermalMode _thermalMode;
    private BoosterTab _tab = BoosterTab.Boost;
    private readonly SystemMetrics _metrics = new();
    private readonly Queue<double> _cpuWindow = new();
    private DispatcherTimer? _metricsTimer;
    private MetricsSample _baseline;
    private MetricsSample _current;
    private GpuInfo? _gpu;
    private double _gain;
    private double _progress;
    private string _progressText = string.Empty;
    private double _ramUsedPercent;
    private string _ramUsedText = "—", _ramNote = string.Empty, _wifiText = "—", _wifiSub = string.Empty;
    private string _cpuText = "—", _gpuText = "—", _gpuSub = string.Empty,
        _driverText = "—", _driverSub = string.Empty;

    public BoosterViewModel(string dataDirectory)
    {
        _host = new BoosterHost(dataDirectory);
        RefreshPanel = new RefreshViewModel(_host);
        StartupPanel = new StartupViewModel(_host.Startup);
        ReportPanel = new SessionReportViewModel(_host);
        _host.SessionSaved += _ => _ui.BeginInvoke(new Action(() => { var __ = ReportPanel.LoadAsync(); }));
        Advice = new ObservableCollection<string>();
        Suggestions = new ObservableCollection<BoosterSuggestionRowViewModel>();
        ScanGamesCommand = new AsyncRelayCommand(ScanGamesAsync, () => IsReady && !_scanningGames);
        ApplyPresetCommand = new RelayCommand(parameter => _ = ApplyPresetAsync(parameter as string));
        RefreshPanel.OptionsRequested += () => Tab = BoosterTab.Tweaks;
        Tweaks = new ObservableCollection<BoosterTweakRowViewModel>();
        Games = new ObservableCollection<BoosterGameRowViewModel>();

        ToggleManualCommand = new AsyncRelayCommand(ToggleManualAsync, () => IsReady && !IsBusy);
        RestoreAllCommand = new AsyncRelayCommand(RestoreAllAsync, () => IsReady && !IsBusy);
        AddGameCommand = new AsyncRelayCommand(AddGameAsync, () => IsReady && !IsBusy);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin);

        _host.StatusChanged += status => _ui.BeginInvoke(() => ApplyStatus(status));
    }

    public string Title => LocalizationService.T("Booster.Title");
    public string Subtitle => LocalizationService.T("Booster.Subtitle");

    public RefreshViewModel RefreshPanel { get; }
    public StartupViewModel StartupPanel { get; }
    public SessionReportViewModel ReportPanel { get; }
    public ObservableCollection<string> Advice { get; }
    public ObservableCollection<BoosterSuggestionRowViewModel> Suggestions { get; }
    public ICommand ScanGamesCommand { get; }
    private bool _scanningGames;
    public bool IsScanningGames => _scanningGames;
    public bool HasNoSuggestions => Suggestions.Count == 0 && !_scanningGames;
    public ICommand ApplyPresetCommand { get; }
    public ObservableCollection<BoosterTweakRowViewModel> Tweaks { get; }
    public ObservableCollection<BoosterGameRowViewModel> Games { get; }

    public ICommand ToggleManualCommand { get; }
    public ICommand RestoreAllCommand { get; }
    public ICommand AddGameCommand { get; }
    public ICommand RestartAsAdminCommand { get; }

    public BoosterTab Tab
    {
        get => _tab;
        set
        {
            if (SetProperty(ref _tab, value))
            {
                OnPropertyChanged(nameof(ShowBoostTab));
                OnPropertyChanged(nameof(ShowTweaksTab));
                OnPropertyChanged(nameof(ShowGamesTab));
                OnPropertyChanged(nameof(ShowStartupTab));
                OnPropertyChanged(nameof(ShowReportTab));
                if (value == BoosterTab.Report)
                {
                    _ = ReportPanel.LoadAsync();
                }

                if (value == BoosterTab.Games && IsReady && Suggestions.Count == 0)
                {
                    _ = ScanGamesAsync();
                }

                if (value == BoosterTab.Startup)
                {
                    _ = StartupPanel.LoadAsync();
                }

                if (value == BoosterTab.Boost && IsReady)
                {
                    _ = RefreshPanel.LoadAsync();
                }
            }
        }
    }

    public bool ShowBoostTab => _tab == BoosterTab.Boost;
    public bool ShowTweaksTab => _tab == BoosterTab.Tweaks;
    public bool ShowGamesTab => _tab == BoosterTab.Games;
    public bool ShowStartupTab => _tab == BoosterTab.Startup;
    public bool ShowReportTab => _tab == BoosterTab.Report;

    /// <summary>Measured gain in percent (CPU load points removed + share of RAM freed).</summary>
    public double Gain { get => _gain; private set => SetProperty(ref _gain, value); }

    /// <summary>Applied tweaks / enabled tweaks, 0..1: the filled part of the gauge arc.</summary>
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }

    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }
    public string CpuText { get => _cpuText; private set => SetProperty(ref _cpuText, value); }
    public string RamUsedText { get => _ramUsedText; private set => SetProperty(ref _ramUsedText, value); }
    public string RamNote { get => _ramNote; private set => SetProperty(ref _ramNote, value); }
    public double RamUsedPercent { get => _ramUsedPercent; private set => SetProperty(ref _ramUsedPercent, value); }
    public string WifiText { get => _wifiText; private set => SetProperty(ref _wifiText, value); }
    public string WifiSub { get => _wifiSub; private set => SetProperty(ref _wifiSub, value); }
    public string GpuText { get => _gpuText; private set => SetProperty(ref _gpuText, value); }
    public string GpuSub { get => _gpuSub; private set => SetProperty(ref _gpuSub, value); }
    public string DriverText { get => _driverText; private set => SetProperty(ref _driverText, value); }
    public string DriverSub { get => _driverSub; private set => SetProperty(ref _driverSub, value); }

    public string Headline => !IsReady ? LocalizationService.T("Booster.StateLoading")
        : _state == EngineState.Boosting ? LocalizationService.T("Booster.HeadlineOn")
        : _state == EngineState.GracePeriod ? LocalizationService.T("Booster.StateGrace")
        : LocalizationService.T("Booster.HeadlineIdle");

    public bool IsAdmin => BoosterHost.IsAdministrator;
    public bool NeedsAdmin => !IsAdmin;

    public bool IsReady
    {
        get => _isReady;
        private set
        {
            if (SetProperty(ref _isReady, value))
            {
                RaiseCommands();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseCommands();
            }
        }
    }

    public bool IsBoosting => _state != EngineState.Idle;

    public string StateText => _state switch
    {
        EngineState.Boosting when _manual && string.IsNullOrEmpty(_gameNames) =>
            LocalizationService.T("Booster.StateManual"),
        EngineState.Boosting => string.Format(LocalizationService.T("Booster.StateBoosting"), _gameNames),
        EngineState.GracePeriod => LocalizationService.T("Booster.StateGrace"),
        _ => IsReady ? LocalizationService.T("Booster.StateIdle") : LocalizationService.T("Booster.StateLoading")
    };

    public string ManualButtonText => LocalizationService.T(
        _manual ? "Booster.StopManual" : "Booster.StartManual");

    public string HardwareText
    {
        get => _hardwareText;
        private set => SetProperty(ref _hardwareText, value);
    }

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(_message);

    public string OemWarningText => _oemWarning is null
        ? string.Empty
        : string.Format(LocalizationService.T("Booster.OemWarning"), _oemWarning);

    public bool HasOemWarning => _oemWarning is not null;

    private bool _onBattery;

    /// <summary>A laptop on battery runs far slower than on the charger; no tweak makes up for that.</summary>
    public bool OnBattery
    {
        get => _onBattery;
        private set => SetProperty(ref _onBattery, value);
    }

    private static bool IsOnBattery()
    {
        // ACLineStatus 0 = battery; BatteryFlag 128 = no battery (desktop).
        return GetSystemPowerStatus(out var status) && status.ACLineStatus == 0 && status.BatteryFlag != 128;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    public bool HasNoGames => Games.Count == 0;

    private string _machineText = string.Empty;
    private string _machineSub = string.Empty;
    private string _suggestText = string.Empty;

    /// <summary>"Weak / Medium / Good" with the points, e.g. "Trung bình (4/6)".</summary>
    public string MachineText { get => _machineText; private set => SetProperty(ref _machineText, value); }
    public string MachineSub { get => _machineSub; private set => SetProperty(ref _machineSub, value); }
    public string SuggestText { get => _suggestText; private set => SetProperty(ref _suggestText, value); }

    private void UpdateMachine()
    {
        var hw = _host.Hardware;
        var discrete = _gpu is { } g && System.Text.RegularExpressions.Regex.IsMatch(
            g.Name, "NVIDIA|GeForce|Radeon (RX|Pro)|Arc ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var rating = MachineScore.Rate(new MachineFacts(hw, Environment.ProcessorCount, discrete, _gpu?.DriverAgeMonths));
        MachineText = string.Format(LocalizationService.T("Machine.Rating"),
            LocalizationService.T("Machine.Level." + rating.Level), rating.Points);
        MachineSub = string.Format(LocalizationService.T("Machine.Facts"), Environment.ProcessorCount,
            hw.TotalRamGb, _gpu?.Name ?? "—");
        SuggestText = string.Format(LocalizationService.T("Machine.Suggest"),
            LocalizationService.T("Preset." + PresetFactory.Suggest(hw, rating.Level)));

        Advice.Clear();
        foreach (var key in rating.Advice) Advice.Add(LocalizationService.T("Advice." + key));
        OnPropertyChanged(nameof(HasAdvice));
    }

    public bool HasAdvice => Advice.Count > 0;

    private async Task ApplyPresetAsync(string? name)
    {
        if (!Enum.TryParse<Preset>(name, out var preset)) return;
        await RunAsync(() => _host.ApplyPresetAsync(preset), after: () =>
        {
            Refresh();
            Message = string.Format(LocalizationService.T("Preset.Applied"), LocalizationService.T("Preset." + preset));
        });
    }

    public ThermalMode ThermalMode
    {
        get => _thermalMode;
        set
        {
            if (SetProperty(ref _thermalMode, value) && IsReady)
            {
                _ = _host.SetThermalModeAsync(value);
            }
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            await _host.InitializeAsync().ConfigureAwait(true);
            _gpu = await Task.Run(SystemMetrics.ReadGpu).ConfigureAwait(true);
            IsReady = true;
            _ = RefreshPanel.LoadAsync();
            _baseline = _current = _metrics.Sample();
            _metricsTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1.5) };
            _metricsTimer.Tick += (_, _) => UpdateMetrics();
            _metricsTimer.Start();
            Refresh();
            ApplyStatus(_host.Status);
        }
        catch (Exception exception)
        {
            Message = string.Format(LocalizationService.T("Booster.InitFailed"), exception.Message);
        }
    }

    /// <summary>Rebuilds the localized rows (language change) from the host state.</summary>
    public void Refresh()
    {
        if (!_host.IsInitialized)
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(StateText));
            return;
        }

        var hw = _host.Hardware;
        HardwareText = string.Format(
            LocalizationService.T("Booster.HardwareValue"),
            LocalizationService.T(hw.IsLaptop ? "Booster.Laptop" : "Booster.Desktop"),
            hw.TotalRamGb,
            LocalizationService.T(hw.SystemDiskIsHdd ? "Booster.Hdd" : "Booster.Ssd"),
            LocalizationService.T(hw.HasWifi ? "Booster.WifiYes" : "Booster.WifiNo"));

        _thermalMode = _host.Settings.ThermalMode;
        OnPropertyChanged(nameof(ThermalMode));

        Tweaks.Clear();
        foreach (var info in _host.Catalog)
        {
            var row = new BoosterTweakRowViewModel(this, info, _host.IsOn(info.Id), _host.IsApplicable(info.Id));
            Tweaks.Add(row);
        }

        RefreshGames();
        UpdateMachine();
        _oemWarning = _host.OemWarning;
        OnPropertyChanged(nameof(OemWarningText));
        OnPropertyChanged(nameof(HasOemWarning));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ManualButtonText));
        ApplyStatus(_host.Status);
    }

    public void OnTweakToggled(BoosterTweakRowViewModel row)
    {
        if (!IsReady)
        {
            return;
        }

        _ = RunAsync(() => _host.SetTweakEnabledAsync(row.Id, row.IsOn), after: () => ApplyStatus(_host.Status));
    }

    public Task ShutdownAsync() => _host.ShutdownAsync();

    private async Task ScanGamesAsync()
    {
        _scanningGames = true;
        OnPropertyChanged(nameof(IsScanningGames));
        OnPropertyChanged(nameof(HasNoSuggestions));
        (ScanGamesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        try
        {
            var found = await Task.Run(() => GameDiscovery.Find(_host.Settings)).ConfigureAwait(true);
            Suggestions.Clear();
            foreach (var suggestion in found)
            {
                var row = default(BoosterSuggestionRowViewModel);
                row = new BoosterSuggestionRowViewModel(suggestion,
                    new AsyncRelayCommand(() => AddSuggestionAsync(row!)));
                Suggestions.Add(row);
            }
        }
        catch (Exception exception)
        {
            Message = exception.Message;
        }
        finally
        {
            _scanningGames = false;
            OnPropertyChanged(nameof(IsScanningGames));
            OnPropertyChanged(nameof(HasNoSuggestions));
            (ScanGamesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Only a click adds a game; nothing is added automatically.</summary>
    private async Task AddSuggestionAsync(BoosterSuggestionRowViewModel row)
    {
        await RunAsync(() => _host.AddGameAsync(row.Path), after: () =>
        {
            Suggestions.Remove(row);
            OnPropertyChanged(nameof(HasNoSuggestions));
            RefreshGames();
            ApplyStatus(_host.Status);
            if (NeedsAdmin)
            {
                Message = LocalizationService.T("Booster.GameNeedsAdmin");
            }
        });
    }

    private void RefreshGames()
    {
        Games.Clear();
        foreach (var game in _host.Settings.Games)
        {
            Games.Add(new BoosterGameRowViewModel(game,
                new AsyncRelayCommand(() => RemoveGameAsync(game))));
        }

        OnPropertyChanged(nameof(HasNoGames));

        // Disk warnings need WMI, so they fill in after the list is already on screen.
        var rows = Games.ToList();
        _ = Task.Run(() => rows.Select(r => (r, GameWarningText.Build(GameDiscovery.WarningsFor(r.Path)))).ToList())
            .ContinueWith(t =>
            {
                foreach (var (row, text) in t.Result)
                {
                    row.WarningText = text;
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ApplyStatus(EngineStatus status)
    {
        _state = status.State;
        _manual = status.Manual;
        _gameNames = string.Join(", ", status.ActiveGameNames);
        foreach (var row in Tweaks)
        {
            row.SetStatus(status.Tweaks.FirstOrDefault(t => t.TweakId == row.Id));
        }

        OnPropertyChanged(nameof(IsBoosting));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(ManualButtonText));
        UpdateMetrics();
    }

    /// <summary>Starts a manual boost when nothing is boosting yet (header Boost button).</summary>
    public void BoostIfIdle()
    {
        if (IsReady && !IsBusy && !IsBoosting)
        {
            ToggleManualCommand.Execute(null);
        }
    }

    private void UpdateMetrics()
    {
        if (!IsReady)
        {
            return;
        }

        OnBattery = IsOnBattery();
        var sample = _metrics.Sample();
        _cpuWindow.Enqueue(sample.CpuPercent);
        while (_cpuWindow.Count > 3)
        {
            _cpuWindow.Dequeue();
        }

        var cpu = _cpuWindow.Average();
        _current = sample with { CpuPercent = cpu };

        var boosting = _state == EngineState.Boosting;
        if (!boosting && _state == EngineState.Idle)
        {
            _baseline = _current; // rolling "before" reading while nothing is boosted
        }

        var cpuDrop = boosting ? Math.Max(0, _baseline.CpuPercent - cpu) : 0;
        var ramFreedMb = boosting ? Math.Max(0, _current.AvailableMb - _baseline.AvailableMb) : 0;
        var ramPct = _current.TotalMb > 0 ? ramFreedMb / _current.TotalMb * 100 : 0;
        Gain = Math.Round(Math.Min(99, cpuDrop + ramPct));

        var applicable = Tweaks.Where(t => t.IsOn && t.Applicable && t.Id != "boost.priority").ToList();
        var applied = applicable.Count(t => t.IsApplied);
        Progress = boosting && applicable.Count > 0 ? (double)applied / applicable.Count : 0;
        ProgressText = string.Format(LocalizationService.T("Booster.TweaksApplied"), applied, applicable.Count);

        CpuText = boosting
            ? string.Format(LocalizationService.T("Booster.CpuReduced"), cpuDrop.ToString("0"))
            : string.Format(LocalizationService.T("Booster.CpuLoad"), cpu.ToString("0"));
        var usedMb = Math.Max(0, _current.TotalMb - _current.AvailableMb);
        RamUsedText = string.Format(LocalizationService.T("Booster.RamUsedOfTotal"),
            (usedMb / 1024).ToString("0.0"), (_current.TotalMb / 1024).ToString("0.0"));
        RamUsedPercent = _current.TotalMb > 0 ? usedMb / _current.TotalMb * 100 : 0;
        RamNote = boosting
            ? string.Format(LocalizationService.T("Booster.RamReleased"), ramFreedMb.ToString("0"))
            : LocalizationService.T("Booster.RamInUse");

        var wifi = _host.Hardware.HasWifi ? SystemMetrics.ReadWifi() : null;
        if (wifi is null)
        {
            WifiText = LocalizationService.T(_host.Hardware.HasWifi ? "Booster.WifiOffline" : "Booster.WifiNone");
            WifiSub = string.Empty;
        }
        else
        {
            WifiText = string.Format(LocalizationService.T("Booster.WifiSignal"), wifi.SignalPercent);
            var ping = _host.Gateway.AvgMs;
            WifiSub = $"{wifi.Ssid} · {wifi.TxMbps:0} Mbps" + (ping is { } ms ? $" · {ms:0} ms" : string.Empty);
        }

        var powerApplied = Tweaks.Any(t => t.Id == "boost.power" && t.IsApplied);
        GpuText = LocalizationService.T(boosting && powerApplied ? "Booster.GpuBoosted" : "Booster.GpuNormal");
        GpuSub = _gpu?.Name ?? "—";

        if (_gpu?.DriverAgeMonths is { } months)
        {
            DriverText = LocalizationService.T(months <= 12 ? "Booster.DriverOk" : "Booster.DriverOld");
            DriverSub = string.Format(LocalizationService.T("Booster.DriverAge"), months);
        }
        else
        {
            DriverText = LocalizationService.T("Booster.DriverUnknown");
            DriverSub = string.Empty;
        }
    }

    private Task ToggleManualAsync() =>
        RunAsync(() => _manual ? _host.StopManualAsync() : _host.StartManualAsync());

    private Task RestoreAllAsync() => RunAsync(async () =>
    {
        await _host.RestoreAllAsync();
        _ui.Invoke(() => Message = LocalizationService.T("Booster.Restored"));
    });

    private async Task AddGameAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = LocalizationService.T("Booster.PickGame"),
            Filter = "Executable (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(async () =>
        {
            foreach (var file in dialog.FileNames)
            {
                await _host.AddGameAsync(file);
            }
        }, after: () =>
        {
            RefreshGames();
            ApplyStatus(_host.Status);
            if (NeedsAdmin)
            {
                Message = LocalizationService.T("Booster.GameNeedsAdmin");
            }
        });
    }

    private Task RemoveGameAsync(GameEntry game) =>
        RunAsync(() => _host.RemoveGameAsync(game.Id), after: RefreshGames);

    private async Task RunAsync(Func<Task> work, Action? after = null)
    {
        IsBusy = true;
        Message = string.Empty;
        try
        {
            await Task.Run(work).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            Message = exception.Message;
        }
        finally
        {
            IsBusy = false;
            after?.Invoke();
        }
    }

    private void RaiseCommands()
    {
        (ToggleManualCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RestoreAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (AddGameCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RestartAsAdmin()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null)
            {
                return;
            }

            // The new copy waits for this one to exit (single instance, one booster at a time).
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--after={Environment.ProcessId}",
            });
            HezbClean.App.Services.BackgroundMode.ReleaseInstanceLock();
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // user declined the UAC prompt
        }
    }
}
