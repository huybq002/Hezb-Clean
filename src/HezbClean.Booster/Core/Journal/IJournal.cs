using HezbClean.Booster.Core.Tweaks;

namespace HezbClean.Booster.Core.Journal;

public interface IJournal
{
    /// <summary>Journals the snapshot as Pending. Data is flushed to disk before the task completes.</summary>
    Task<Guid> AddPendingAsync(TweakSnapshot snap, TweakScope scope, Guid? gameId);
    Task MarkAppliedAsync(Guid entryId);
    Task RemoveAsync(Guid entryId);
    Task<IReadOnlyList<JournalEntry>> ReadAllAsync();
}
