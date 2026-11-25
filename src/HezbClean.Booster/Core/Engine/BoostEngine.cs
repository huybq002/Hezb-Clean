using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Journal;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Core.Engine;

/// <summary>
/// Applies Session tweaks when a trigger game starts (or on manual start) and restores them, in
/// reverse order, 10 s after the last game stops. Every change is journaled before it is applied,
/// so <see cref="RecoverAsync"/> can undo a session interrupted by a crash.
/// All public entry points serialize through one gate: ETW events arrive on arbitrary threads.
/// The engine only receives PIDs and exe paths and never opens a handle to a game process.
/// </summary>
public sealed class BoostEngine
{
    internal static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(10);

    private readonly IReadOnlyList<ITweak> _tweaks;
    private readonly IReadOnlyList<IGameTweak> _gameTweaks;
    private readonly IJournal _journal;
    private readonly IProcessLiveness _liveness;
    private readonly Func<TweakContext> _contextFactory;
    private readonly TimeProvider _time;
    private readonly ILogger<BoostEngine> _log;
    private readonly TweakRunner _runner;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private BoostSession? _session;
    private ITimer? _graceTimer;
    private long _graceGeneration;
    private volatile EngineStatus _status = EngineStatus.Idle;

    public BoostEngine(IEnumerable<ITweak> tweaks, IEnumerable<IGameTweak> gameTweaks,
        IJournal journal, IProcessLiveness liveness, Func<TweakContext> contextFactory,
        TimeProvider time, ILogger<BoostEngine> log)
    {
        _tweaks = tweaks.ToList();
        _gameTweaks = gameTweaks.ToList();
        _journal = journal;
        _liveness = liveness;
        _contextFactory = contextFactory;
        _time = time;
        _log = log;
        _runner = new TweakRunner(journal, log);
    }

    /// <summary>Raised outside the gate after any call that changed <see cref="Status"/>.</summary>
    public event EventHandler<EngineStatus>? StatusChanged;

    public EngineStatus Status => _status;

    /// <summary>
    /// Startup: restores every Session journal entry (Pending or Applied; Persistent entries stay),
    /// then scans running processes and starts a new session for any running trigger game.
    /// </summary>
    public Task RecoverAsync(CancellationToken ct) => RunAsync(async () =>
    {
        if (_session is not null) await EndSessionLocked(ct).ConfigureAwait(false);
        await SweepJournalLocked(e => e.Scope == TweakScope.Session, ct).ConfigureAwait(false);

        var ctx = _contextFactory();
        var matcher = new GameMatcher(ctx.Settings.Games);
        foreach (var (pid, exe) in _liveness.Snapshot())
            if (matcher.Match(exe) is { IsTrigger: true } game)
            {
                _log.LogInformation("Recovery found running game {Game} (pid {Pid})", game.DisplayName, pid);
                await StartGameLocked(pid, game, ctx, ct).ConfigureAwait(false);
            }
    }, ct);

    public Task OnProcessStartedAsync(int pid, string exePath, CancellationToken ct) => RunAsync(async () =>
    {
        var ctx = _contextFactory();
        var game = new GameMatcher(ctx.Settings.Games).Match(exePath);
        if (game is not { IsTrigger: true }) return;
        _log.LogInformation("Game {Game} started (pid {Pid})", game.DisplayName, pid);
        await StartGameLocked(pid, game, ctx, ct).ConfigureAwait(false);
    }, ct);

    public Task OnProcessStoppedAsync(int pid, CancellationToken ct) => RunAsync(() =>
    {
        StopGameLocked(pid);
        return Task.CompletedTask;
    }, ct);

    public Task StartManualAsync(CancellationToken ct) => RunAsync(async () =>
    {
        CancelGrace();
        if (_session is not null)
        {
            _session.Manual = true;
            return;
        }
        _session = new BoostSession { Manual = true };
        await ApplySessionLocked(_contextFactory(), null, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>Manual off: restores immediately (no grace) unless a trigger game is still running.</summary>
    public Task StopManualAsync(CancellationToken ct) => RunAsync(async () =>
    {
        if (_session is null) return;
        _session.Manual = false;
        if (!_session.HasHolders) await EndSessionLocked(ct).ConfigureAwait(false);
    }, ct);

    /// <summary>Restores Session + Persistent entries and removes every IGameTweak from every game.</summary>
    public Task RestoreAllAsync(CancellationToken ct) => RunAsync(async () =>
    {
        if (_session is not null) await EndSessionLocked(ct).ConfigureAwait(false);
        await SweepJournalLocked(_ => true, ct).ConfigureAwait(false);
        foreach (var game in _contextFactory().Settings.Games)
            foreach (var gt in _gameTweaks)
                await RemoveGameTweakLocked(gt, game, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>Service stop: restores Session entries only, keeps Persistent ones.</summary>
    public Task RestoreAllSessionAsync(CancellationToken ct) => RunAsync(async () =>
    {
        if (_session is not null) await EndSessionLocked(ct).ConfigureAwait(false);
        await SweepJournalLocked(e => e.Scope == TweakScope.Session, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>Periodic (30 s): a tracked PID that died without a stop event counts as stopped.</summary>
    public Task ReconcileAsync(CancellationToken ct) => RunAsync(() =>
    {
        if (_session is null) return Task.CompletedTask;
        foreach (var pid in _session.Games.Keys.ToList())
            if (!_liveness.IsAlive(pid))
            {
                _log.LogInformation("Pid {Pid} is gone without a stop event; treating it as stopped", pid);
                StopGameLocked(pid);
            }
        return Task.CompletedTask;
    }, ct);

    public Task OnGameAddedAsync(GameEntry g, CancellationToken ct) => RunAsync(async () =>
    {
        var settings = _contextFactory().Settings;
        foreach (var gt in _gameTweaks)
        {
            if (!IsEnabled(gt.Info.Id, settings, g)) continue;
            try
            {
                await gt.ApplyForGameAsync(g, ct).ConfigureAwait(false);
                _runner.SetStatus(gt.Info.Id, true, null);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Game tweak {TweakId} failed for {Game}", gt.Info.Id, g.DisplayName);
                _runner.SetStatus(gt.Info.Id, false, $"apply: {ex.Message}");
            }
        }
    }, ct);

    public Task OnGameRemovedAsync(GameEntry g, CancellationToken ct) => RunAsync(async () =>
    {
        foreach (var gt in _gameTweaks)
            await RemoveGameTweakLocked(gt, g, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>On: Capture/journal/Apply unless already journaled. Off: restore its Persistent entries.</summary>
    public Task SetPersistentTweakAsync(string tweakId, bool enabled, CancellationToken ct) => RunAsync(async () =>
    {
        var tweak = _tweaks.FirstOrDefault(t => t.Info.Id == tweakId && t.Info.Scope == TweakScope.Persistent);
        if (tweak is null)
        {
            _log.LogWarning("Unknown persistent tweak {TweakId}", tweakId);
            return;
        }

        var entries = (await _journal.ReadAllAsync().ConfigureAwait(false))
            .Where(e => e.TweakId == tweakId && e.Scope == TweakScope.Persistent).ToList();
        if (enabled)
        {
            if (entries.Count > 0) return; // already applied (or pending recovery)
            var ctx = WithActiveGames(_contextFactory());
            if (!_runner.IsApplicable(tweak, ctx)) return;
            await _runner.ApplyAsync(tweak, ctx, null, ct).ConfigureAwait(false);
        }
        else
        {
            string? error = null;
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                var e = await _runner.RestoreAsync(tweak, entries[i].EntryId, entries[i].Snapshot, ct)
                    .ConfigureAwait(false);
                error ??= e;
            }
            _runner.SetStatus(tweakId, false, error);
        }
    }, ct);

    // ---- internals (all called under the gate) ----

    private async Task StartGameLocked(int pid, GameEntry game, TweakContext ctx, CancellationToken ct)
    {
        CancelGrace();
        if (_session is not null)
        {
            _session.Games[pid] = game; // join the running session (or reopen within grace)
            return;
        }
        _session = new BoostSession();
        _session.Games[pid] = game;
        await ApplySessionLocked(ctx, game, ct).ConfigureAwait(false);
    }

    private void StopGameLocked(int pid)
    {
        if (_session is null || !_session.Games.Remove(pid, out var game)) return;
        _log.LogInformation("Game {Game} stopped (pid {Pid})", game.DisplayName, pid);
        if (!_session.HasHolders) StartGrace();
    }

    private async Task ApplySessionLocked(TweakContext ctx, GameEntry? game, CancellationToken ct)
    {
        var session = _session!;
        ctx = WithActiveGames(ctx);
        var sessionTweaks = _tweaks.Where(t => t.Info.Scope == TweakScope.Session).ToList();
        _runner.ClearStatuses(sessionTweaks.Select(t => t.Info.Id));
        foreach (var t in sessionTweaks)
        {
            if (!IsEnabled(t.Info.Id, ctx.Settings, game) || !_runner.IsApplicable(t, ctx)) continue;
            var applied = await _runner.ApplyAsync(t, ctx, game?.Id, ct).ConfigureAwait(false);
            if (applied is not null) session.Applied.Add(applied);
        }
    }

    private async Task EndSessionLocked(CancellationToken ct)
    {
        CancelGrace();
        var session = _session!;
        for (var i = session.Applied.Count - 1; i >= 0; i--)
        {
            var a = session.Applied[i];
            var error = await _runner.RestoreAsync(a.Tweak, a.EntryId, a.Snapshot, ct).ConfigureAwait(false);
            _runner.SetStatus(a.Tweak.Info.Id, false, error);
        }
        _session = null;
        _log.LogInformation("Boost session ended");
    }

    /// <summary>Restores matching journal entries newest first. Unknown tweak ids are kept and logged.</summary>
    private async Task SweepJournalLocked(Func<JournalEntry, bool> filter, CancellationToken ct)
    {
        var entries = await _journal.ReadAllAsync().ConfigureAwait(false);
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            if (!filter(e)) continue;
            var tweak = _tweaks.FirstOrDefault(t => t.Info.Id == e.TweakId);
            if (tweak is null)
            {
                _log.LogWarning("Journal entry {EntryId} has unknown tweak id {TweakId}; kept", e.EntryId, e.TweakId);
                continue;
            }
            var error = await _runner.RestoreAsync(tweak, e.EntryId, e.Snapshot, ct).ConfigureAwait(false);
            _runner.SetStatus(e.TweakId, false, error);
        }
    }

    private async Task RemoveGameTweakLocked(IGameTweak gt, GameEntry game, CancellationToken ct)
    {
        try
        {
            await gt.RemoveForGameAsync(game, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Removing game tweak {TweakId} for {Game} failed", gt.Info.Id, game.DisplayName);
            _runner.SetStatus(gt.Info.Id, false, $"remove: {ex.Message}");
        }
    }

    private void StartGrace()
    {
        CancelGrace();
        var generation = _graceGeneration;
        _graceTimer = _time.CreateTimer(_ => _ = GraceElapsedAsync(generation), null,
            GracePeriod, Timeout.InfiniteTimeSpan);
        _log.LogInformation("Last game closed; restoring in {Seconds}s unless a game reopens", GracePeriod.TotalSeconds);
    }

    private void CancelGrace()
    {
        _graceGeneration++;
        _graceTimer?.Dispose();
        _graceTimer = null;
    }

    /// <summary>Timer callback: goes through the same gate; stale generations are ignored.</summary>
    private async Task GraceElapsedAsync(long generation)
    {
        try
        {
            await RunAsync(async () =>
            {
                if (generation != _graceGeneration || _graceTimer is null) return;
                if (_session is null || _session.HasHolders)
                {
                    CancelGrace();
                    return;
                }
                await EndSessionLocked(CancellationToken.None).ConfigureAwait(false);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Restore after grace period failed");
        }
    }

    private TweakContext WithActiveGames(TweakContext ctx) =>
        ctx with { ActiveGames = _session?.ActiveGames() ?? [] };

    /// <summary>Per-game override wins over the global setting; a tweak missing from settings is off.</summary>
    private static bool IsEnabled(string id, Settings settings, GameEntry? game) =>
        game is not null && game.TweakOverrides.TryGetValue(id, out var o)
            ? o
            : settings.TweakEnabled.TryGetValue(id, out var v) && v;

    private async Task RunAsync(Func<Task> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        EngineStatus? changed;
        try
        {
            await body().ConfigureAwait(false);
        }
        finally
        {
            changed = PublishStatusLocked();
            _gate.Release();
            if (changed is not null) RaiseStatusChanged(changed);
        }
    }

    private EngineStatus? PublishStatusLocked()
    {
        var state = _session is null ? EngineState.Idle
            : _graceTimer is not null ? EngineState.GracePeriod
            : EngineState.Boosting;
        var names = _session?.ActiveGames().Select(g => g.DisplayName).Distinct().ToList() ?? [];
        var next = new EngineStatus(state, names, _runner.Statuses(), _session?.Manual ?? false);
        var prev = _status;
        if (prev.State == next.State && prev.Manual == next.Manual
            && prev.ActiveGameNames.SequenceEqual(next.ActiveGameNames)
            && prev.Tweaks.SequenceEqual(next.Tweaks))
            return null;
        _status = next;
        return next;
    }

    private void RaiseStatusChanged(EngineStatus status)
    {
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception ex) { _log.LogError(ex, "StatusChanged handler threw"); }
    }
}
