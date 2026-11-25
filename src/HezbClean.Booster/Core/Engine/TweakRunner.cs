using HezbClean.Booster.Core.Journal;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Core.Engine;

/// <summary>
/// Per-tweak apply/restore protocol plus the per-tweak status table. Every failure is caught,
/// logged and recorded so one tweak never blocks another. Called only under the engine gate.
/// </summary>
internal sealed class TweakRunner(IJournal journal, ILogger log)
{
    private readonly List<string> _order = new();
    private readonly Dictionary<string, TweakStatus> _statuses = new();

    public IReadOnlyList<TweakStatus> Statuses() => _order.Select(id => _statuses[id]).ToList();

    public void SetStatus(string id, bool applied, string? error)
    {
        if (!_statuses.ContainsKey(id)) _order.Add(id);
        _statuses[id] = new TweakStatus(id, applied, error);
    }

    public void ClearStatuses(IEnumerable<string> ids)
    {
        foreach (var id in ids)
            if (_statuses.Remove(id)) _order.Remove(id);
    }

    public bool IsApplicable(ITweak t, TweakContext ctx)
    {
        try { return t.IsApplicable(ctx.Hardware); }
        catch (Exception ex)
        {
            Fail(t.Info.Id, "applicability", ex);
            return false;
        }
    }

    /// <summary>
    /// Capture -> journal Pending -> Apply -> MarkApplied. The journal write is durable before Apply;
    /// if it throws, the tweak is not applied. A failure after the journal write rolls back this tweak.
    /// </summary>
    public async Task<AppliedTweak?> ApplyAsync(ITweak t, TweakContext ctx, Guid? gameId, CancellationToken ct)
    {
        var id = t.Info.Id;
        TweakSnapshot snap;
        try { snap = await t.CaptureAsync(ctx, ct).ConfigureAwait(false); }
        catch (Exception ex) { Fail(id, "capture", ex); return null; }

        Guid entryId;
        try { entryId = await journal.AddPendingAsync(snap, t.Info.Scope, gameId).ConfigureAwait(false); }
        catch (Exception ex) { Fail(id, "journal", ex); return null; }

        try
        {
            await t.ApplyAsync(ctx, ct).ConfigureAwait(false);
            await journal.MarkAppliedAsync(entryId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var error = Fail(id, "apply", ex);
            // Roll back this tweak only; never cancel a rollback.
            var rollbackError = await RestoreAsync(t, entryId, snap, CancellationToken.None).ConfigureAwait(false);
            if (rollbackError is not null) SetStatus(id, false, $"{error}; rollback: {rollbackError}");
            return null;
        }

        log.LogInformation("Tweak {TweakId} applied", id);
        SetStatus(id, true, null);
        return new AppliedTweak(t, entryId, snap);
    }

    /// <summary>
    /// Restores one journaled tweak. Restored / SkippedUserChanged remove the journal entry (the user's
    /// own value wins). Failed or a throw keeps the entry for retry by the next recovery.
    /// Returns null on success, otherwise the error text. Does not touch the status table.
    /// </summary>
    public async Task<string?> RestoreAsync(ITweak t, Guid entryId, TweakSnapshot snap, CancellationToken ct)
    {
        var id = t.Info.Id;
        RestoreResult result;
        try { result = await t.RestoreAsync(snap, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            log.LogError(ex, "Restore of tweak {TweakId} threw; journal entry kept for retry", id);
            return $"restore: {ex.Message}";
        }

        switch (result)
        {
            case RestoreResult.Failed:
                log.LogError("Restore of tweak {TweakId} failed; journal entry kept for retry", id);
                return "restore: failed";
            case RestoreResult.SkippedUserChanged:
                log.LogInformation(
                    "Tweak {TweakId} not restored: the user changed the value during the session; keeping the user's value", id);
                break;
            default:
                log.LogInformation("Tweak {TweakId} restored", id);
                break;
        }

        try { await journal.RemoveAsync(entryId).ConfigureAwait(false); }
        catch (Exception ex)
        {
            log.LogError(ex, "Tweak {TweakId} restored but its journal entry could not be removed", id);
            return $"journal: {ex.Message}";
        }
        return null;
    }

    private string Fail(string id, string stage, Exception ex)
    {
        log.LogError(ex, "Tweak {TweakId} failed at {Stage}", id, stage);
        var error = $"{stage}: {ex.Message}";
        SetStatus(id, false, error);
        return error;
    }
}
