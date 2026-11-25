using System.Security.Principal;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Engine;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Journal;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Hardware;
using HezbClean.Booster.Platform.Power;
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
        var journal = new FileJournal(Path.Combine(_dir, "journal.json"));
        var power = new PowerApi();
        _standby = new StandbyPurgeTweak(TimeProvider.System, new FileLogger<StandbyPurgeTweak>(logPath));
        _tweaks =
        [
            new PowerModeTweak(power, _oem, new FileLogger<PowerModeTweak>(logPath)),
            new ThermalModeTweak(power, new FileLogger<ThermalModeTweak>(logPath)),
            new WifiPowerTweak(power, new FileLogger<WifiPowerTweak>(logPath)),
            _standby,
            new GameDvrTweak(_user, new FileLogger<GameDvrTweak>(logPath)),
        ];
        _gameTweaks = [new IfeoPriorityTweak()];
        _engine = new BoostEngine(_tweaks, _gameTweaks, journal, _watcher,
            () => new TweakContext(_hardware, _settings, [], _user.GetSid()),
            TimeProvider.System, new FileLogger<BoostEngine>(logPath));
        _engine.StatusChanged += (_, status) => StatusChanged?.Invoke(status);
    }

    /// <summary>Raised on a worker thread; marshal to the UI thread before touching bindings.</summary>
    public event Action<EngineStatus>? StatusChanged;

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

    public bool IsInitialized => _initialized;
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
            var defaults = DefaultSettingsFactory.Create(_hardware);
            // Persistent registry changes are opt-in inside Hezb Clean: nothing is rewritten
            // silently the first time the app starts.
            defaults.TweakEnabled["boost.gamedvr"] = false;
            return defaults;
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
            DisplayName = Path.GetFileNameWithoutExtension(exePath),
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
        finally { _standby.Dispose(); }
    }

    public void Dispose()
    {
        _timer?.Dispose();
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
