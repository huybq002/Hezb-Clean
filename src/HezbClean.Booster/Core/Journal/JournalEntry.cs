using HezbClean.Booster.Core.Tweaks;

namespace HezbClean.Booster.Core.Journal;

public enum JournalState { Pending, Applied }

public sealed record JournalEntry(Guid EntryId, string TweakId, TweakScope Scope,
    TweakSnapshot Snapshot, JournalState State, DateTimeOffset At, Guid? GameId);
