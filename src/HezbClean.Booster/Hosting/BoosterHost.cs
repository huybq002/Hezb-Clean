using System.Security.Principal;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Engine;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Journal;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Hardware;
using HezbClean.Booster.Core.Network;
using HezbClean.Booster.Core.Processes;
using HezbClean.Booster.Core.Sessions;
using HezbClean.Booster.Platform.Network;
using HezbClean.Booster.Platform.Power;
using HezbClean.Booster.Platform.Processes;
using HezbClean.Booster.Platform.Startup;
using HezbClean.Booster.Platform.Tweaks;
using HezbClean.Booster.Platform.Users;

namespace HezbClean.Booster.Hosting;

/// <summary>
/// In-process Booster: owns settings, journal, the tweak engine and a polling process watcher.
/// Runs inside the Hezb Clean app instead of a Windows service, so tweaks that need administrator
/// rights (IFEO, standby purge) report an error until the app is started elevated.
/// </summary>
public sealed class BoosterHost : IDisposable
{
    private readonly string _dir;
    private readonly SettingsStore _store;
    private readonly ConsoleUser _user = new();
    private readonly ProcessWatcher _watcher = new();
    private readonly IReadOnlyList<ITweak> _tweaks;
    private readonly IReadOnlyList<IGameTweak> _gameTweaks;
    private readonly BoostEngine _engine;
    private readonly StandbyPurgeTweak _standby;
    private readonly OemToolDetector _oem = new();
    private readonly PingMonitor _ping = new(TimeProvider.System);
    private readonly SessionRecorder _recorder;
    private readonly WlanScanTweak _wlanScan;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly Dictionary<int, GameEntry> _tracked = new();
    private Timer? _timer;
    private int _ticks;
    private bool _initialized;
    private Settings _settings = new();
    private HardwareProfile _hardware = new(false, false, 0, false, false, 0, false);

    public BoosterHost(string dataDirectory)
    {
        _dir = Path.Combine(dataDirectory, "booster");
        var logPath = Path.Combine(_dir, "booster.log");
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        Sessions = new SessionStore(Path.Combine(_dir, "sessions.json"));
        _recorder = new SessionRecorder(Sessions, _ping);
        _recorder.Saved += r => SessionSaved?.Invoke(r);
        var journal = new FileJournal(Path.Combine(_dir, "journal.json"));
        var power = new PowerApi();
        _standby = new StandbyPurgeTweak(TimeProvider.System, new FileLogger<StandbyPurgeTweak>(logPath));
        _wlanScan = new WlanScanTweak(new FileLogger<WlanScanTweak>(logPath));
        var rules = ProcessRules.LoadEmbedded();
        var snapshots = new ProcessSnapshotProvider();
        _tweaks =
        [
            new PowerModeTweak(power, _oem, new FileLogger<PowerModeTweak>(logPath)),
            new ThermalModeTweak(power, new FileLogger<ThermalModeTweak>(logPath)),
            new WifiPowerTweak(power, new FileLogger<WifiPowerTweak>(logPath)),
            _standby,
            new GameDvrTweak(_user, new FileLogger<GameDvrTweak>(logPath)),
            _wlanScan,
            new DiskServicesTweak(new FileLogger<DiskServicesTweak>(logPath)),
            new GameModeTweak(new FileLogger<GameModeTweak>(logPath)),
            new DeliveryOptimizationTweak(new FileLogger<DeliveryOptimizationTweak>(logPath)),
            new BackgroundProcessTweak(BackgroundMode.Deprioritize, rules, snapshots, _watcher, new FileLogger<BackgroundProcessTweak>(logPath)),
            new BackgroundProcessTweak(BackgroundMode.AutoClose, rules, snapshots, _watcher, new FileLogger<BackgroundProcessTweak>(logPath)),
        ];
        _gameTweaks = [new IfeoPriorityTweak()];
        _engine = new BoostEngine(_tweaks, _gameTweaks, journal, _watcher,
            () => new TweakContext(_hardware, _settings, [], _user.GetSid()),
            TimeProvider.System, new FileLogger<BoostEngine>(logPath));
        Refresh = new RefreshService(_watcher, () => _user.GetSid());
        _engine.StatusChanged += (_, status) =>
        {
            // Ping only while boosting, and only when the user did not turn it off.
            if (status.State != EngineState.Idle && _settings.PingEnabled) _ping.Start(_settings.PingTarget);
            else _ping.Stop();

            // One report per boost session; the grace period still counts as the same session.
            if (status.State != EngineState.Idle)
                _recorder.Start(status.ActiveGameNames.Count > 0 ? string.Join(", ", status.ActiveGameNames) : "");
            else
                _recorder.Stop();
            StatusChanged?.Invoke(status);
        };
    }

    /// <summary>Raised on a worker thread; marshal to the UI thread before touching bindings.</summary>
    public event Action<EngineStatus>? StatusChanged;

    /// <summary>Finished boost sessions, newest first (at most 50).</summary>
    public SessionStore Sessions { get; }

    /// <summary>Raised on a worker thread after a session report was stored.</summary>
    public event Action<SessionRecord>? SessionSaved;

    /// <summary>Raised after the settings object changed (game list, toggles, thermal mode).</summary>
    public event Action? SettingsChanged;

    public static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Apps that start with Windows (Task Manager compatible on/off).</summary>
    public StartupManager Startup { get; } = new(ProcessRules.LoadEmbedded());

    /// <summary>One-shot "feel like a restart" cleanup.</summary>
    public RefreshService Refresh { get; }

    public bool IsInitialized => _initialized;

    /// <summary>Ping to the default gateway (Wi-Fi health); null samples until a boost runs.</summary>
    public PingSummary Gateway => _ping.Gateway;

    /// <summary>Ping to the configured internet target.</summary>
    public PingSummary Target => _ping.Target;
    public EngineStatus Status => _engine.Status;
    public Settings Settings => _settings;
    public HardwareProfile Hardware => _hardware;
    public IReadOnlyList<TweakInfo> Catalog =>
        _tweaks.Select(t => t.Info).Concat(_gameTweaks.Select(g => g.Info)).ToList();

    /// <summary>Name of a vendor power tool that may override the performance mode, or null.</summary>
    public string? OemWarning => _oem.Detect();

    public bool IsApplicable(string tweakId) =>
        _tweaks.FirstOrDefault(t => t.Info.Id == tweakId)?.IsApplicable(_hardware) ?? true;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        _hardware = await Task.Run(() => new HardwareScanner().Scan(), ct).ConfigureAwait(false);
        _settings = _store.LoadOrCreate(() =>
        {
            // Hezb Clean defaults: persistent registry changes and app closing stay opt-in.
            return PresetFactory.CleanDefaults(_hardware);
        });
        _store.Save(_settings);

        // Undo anything a crashed session left behind, then pick up games that are already running.
        await _engine.RecoverAsync(ct).ConfigureAwait(false);
        foreach (var (pid, exe) in _watcher.Snapshot())
            if (new GameMatcher(_settings.Games).Match(exe) is { IsTrigger: true } game)
                _tracked[pid] = game;

        // Persistent tweaks (Game DVR) follow their toggle.
        foreach (var t in _tweaks.Where(t => t.Info.Scope == TweakScope.Persistent))
            await _engine.SetPersistentTweakAsync(t.Info.Id, IsOn(t.Info.Id), ct).ConfigureAwait(false);

        _initialized = true;
        _timer = new Timer(_ => _ = PollAsync(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    /// <summary>Sets every toggle and the thermal mode of a preset. Persistent tweaks are applied or undone at once.</summary>
    public async Task ApplyPresetAsync(Preset preset)
    {
        var (toggles, thermal) = PresetFactory.Build(preset, _hardware);
        foreach (var (id, value) in toggles)
            if (_settings.TweakEnabled.GetValueOrDefault(id) != value)
                await SetTweakEnabledAsync(id, value).ConfigureAwait(false);
        await SetThermalModeAsync(thermal).ConfigureAwait(false);
    }

    public bool IsOn(string tweakId) => _settings.TweakEnabled.TryGetValue(tweakId, out var v) && v;

    public async Task SetTweakEnabledAsync(string tweakId, bool enabled)
    {
        _settings.TweakEnabled[tweakId] = enabled;
        Save();
        if (_tweaks.Any(t => t.Info.Id == tweakId && t.Info.Scope == TweakScope.Persistent))
            await _engine.SetPersistentTweakAsync(tweakId, enabled, CancellationToken.None).ConfigureAwait(false);
        else if (_gameTweaks.Any(g => g.Info.Id == tweakId))
            await ReapplyGameTweaksAsync().ConfigureAwait(false);
    }

    public Task SetThermalModeAsync(ThermalMode mode)
    {
        _settings.ThermalMode = mode;
        Save();
        return Task.CompletedTask;
    }

    public async Task<GameEntry?> AddGameAsync(string exePath)
    {
        if (!File.Exists(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var key = PathNormalizer.TryNormalize(exePath);
        if (key is null || _settings.Games.Any(g => PathNormalizer.TryNormalize(g.ExePath) == key)) return null;

        var game = new GameEntry
        {
            ExePath = Path.GetFullPath(exePath),
            DisplayName = HezbClean.Booster.Platform.Games.GameNames.For(exePath),
        };
        _settings.Games.Add(game);
        Save();
        await _engine.OnGameAddedAsync(game, CancellationToken.None).ConfigureAwait(false);
        return game;
    }

    public async Task RemoveGameAsync(Guid id)
    {
        var game = _settings.Games.FirstOrDefault(g => g.Id == id);
        if (game is null) return;
        await _engine.OnGameRemovedAsync(game, CancellationToken.None).ConfigureAwait(false);
        _settings.Games.Remove(game);
        Save();
    }

    public Task StartManualAsync() => _engine.StartManualAsync(CancellationToken.None);
    public Task StopManualAsync() => _engine.StopManualAsync(CancellationToken.None);

    /// <summary>Undoes every journaled tweak and removes per-game IFEO entries.</summary>
    public Task RestoreAllAsync() => _engine.RestoreAllAsync(CancellationToken.None);

    /// <summary>App exit: restore session tweaks, keep persistent ones.</summary>
    public async Task ShutdownAsync()
    {
        _timer?.Dispose();
        _timer = null;
        if (!_initialized) return;
        try { await _engine.RestoreAllSessionAsync(CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            _recorder.Stop();
            _ping.Stop();
            _wlanScan.Dispose();
            _standby.Dispose();
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _recorder.Dispose();
        _ping.Dispose();
        _pollGate.Dispose();
    }

    private async Task ReapplyGameTweaksAsync()
    {
        foreach (var game in _settings.Games.ToList())
        {
            await _engine.OnGameRemovedAsync(game, CancellationToken.None).ConfigureAwait(false);
            await _engine.OnGameAddedAsync(game, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task PollAsync()
    {
        if (!await _pollGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            var matcher = new GameMatcher(_settings.Games);
            var running = new Dictionary<int, GameEntry>();
            foreach (var (pid, exe) in _watcher.Snapshot())
                if (matcher.Match(exe) is { IsTrigger: true } game)
                    running[pid] = game;

            foreach (var (pid, game) in running.Where(kv => !_tracked.ContainsKey(kv.Key)).ToList())
            {
                _tracked[pid] = game;
                await _engine.OnProcessStartedAsync(pid, game.ExePath, CancellationToken.None).ConfigureAwait(false);
            }

            foreach (var pid in _tracked.Keys.Where(k => !running.ContainsKey(k)).ToList())
            {
                _tracked.Remove(pid);
                await _engine.OnProcessStoppedAsync(pid, CancellationToken.None).ConfigureAwait(false);
            }

            if (++_ticks % 15 == 0) await _engine.ReconcileAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // a failed poll is retried on the next tick
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private void Save()
    {
        _store.Save(_settings);
        SettingsChanged?.Invoke();
    }
}
