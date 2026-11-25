using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Journal;
using HezbClean.Booster.Core.Tweaks;

namespace HezbClean.Tests.Booster.Fakes;

/// <summary>Thread-safe ordered record of calls made by the engine to fakes.</summary>
public sealed class CallLog
{
    private readonly List<string> _calls = new();

    public void Add(string call)
    {
        lock (_calls) _calls.Add(call);
    }

    public IReadOnlyList<string> Calls
    {
        get { lock (_calls) return _calls.ToList(); }
    }

    public void Clear()
    {
        lock (_calls) _calls.Clear();
    }
}

public sealed class FakeTweak(string id, CallLog log, TweakScope scope = TweakScope.Session) : ITweak
{
    public TweakInfo Info { get; } = new(id, TweakCategory.Boost, scope, RiskLevel.Low, false);

    public bool Applicable { get; set; } = true;
    public bool ThrowOnCapture { get; set; }
    public bool ThrowOnApply { get; set; }
    public bool ThrowOnRestore { get; set; }
    public RestoreResult RestoreResult { get; set; } = RestoreResult.Restored;

    public int ApplyCount { get; private set; }
    public int RestoreCount { get; private set; }
    public List<TweakSnapshot> RestoredSnapshots { get; } = new();
    public TweakContext? LastContext { get; private set; }

    public bool IsApplicable(HardwareProfile hw) => Applicable;

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        log.Add($"Capture({id})");
        if (ThrowOnCapture) throw new InvalidOperationException($"capture {id} failed");
        return Task.FromResult(new TweakSnapshot(id, $"{{\"id\":\"{id}\"}}", ctx.ConsoleUserSid));
    }

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        log.Add($"Apply({id})");
        LastContext = ctx;
        if (ThrowOnApply) throw new InvalidOperationException($"apply {id} failed");
        ApplyCount++;
        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        log.Add($"Restore({id})");
        RestoreCount++;
        RestoredSnapshots.Add(snapshot);
        if (ThrowOnRestore) throw new InvalidOperationException($"restore {id} failed");
        return Task.FromResult(RestoreResult);
    }
}

public sealed class FakeGameTweak(string id, CallLog log) : IGameTweak
{
    public TweakInfo Info { get; } = new(id, TweakCategory.Boost, TweakScope.Persistent, RiskLevel.Low, false);

    public Task ApplyForGameAsync(GameEntry game, CancellationToken ct)
    {
        log.Add($"ApplyForGame({id},{game.DisplayName})");
        return Task.CompletedTask;
    }

    public Task RemoveForGameAsync(GameEntry game, CancellationToken ct)
    {
        log.Add($"RemoveForGame({id},{game.DisplayName})");
        return Task.CompletedTask;
    }
}

/// <summary>In-memory journal that writes into the shared <see cref="CallLog"/>.</summary>
public sealed class FakeJournal(CallLog log) : IJournal
{
    private readonly List<JournalEntry> _entries = new();

    public bool ThrowOnAdd { get; set; }

    public IReadOnlyList<JournalEntry> Entries
    {
        get { lock (_entries) return _entries.ToList(); }
    }

    public void Seed(JournalEntry e)
    {
        lock (_entries) _entries.Add(e);
    }

    public Task<Guid> AddPendingAsync(TweakSnapshot snap, TweakScope scope, Guid? gameId)
    {
        log.Add($"Journal({snap.TweakId})");
        if (ThrowOnAdd) throw new IOException("journal disk full");
        var e = new JournalEntry(Guid.NewGuid(), snap.TweakId, scope, snap, JournalState.Pending,
            DateTimeOffset.UtcNow, gameId);
        lock (_entries) _entries.Add(e);
        return Task.FromResult(e.EntryId);
    }

    public Task MarkAppliedAsync(Guid entryId)
    {
        lock (_entries)
        {
            var i = _entries.FindIndex(e => e.EntryId == entryId);
            if (i >= 0)
            {
                log.Add($"MarkApplied({_entries[i].TweakId})");
                _entries[i] = _entries[i] with { State = JournalState.Applied };
            }
        }
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid entryId)
    {
        lock (_entries)
        {
            var e = _entries.Find(x => x.EntryId == entryId);
            if (e is not null)
            {
                log.Add($"Remove({e.TweakId})");
                _entries.Remove(e);
            }
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<JournalEntry>> ReadAllAsync() =>
        Task.FromResult<IReadOnlyList<JournalEntry>>(Entries);
}
