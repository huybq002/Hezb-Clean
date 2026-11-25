using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Tweaks;

namespace HezbClean.Booster.Core.Engine;

/// <summary>A tweak that was captured, journaled and applied in the current session.</summary>
internal sealed record AppliedTweak(ITweak Tweak, Guid EntryId, TweakSnapshot Snapshot);

/// <summary>
/// One boost session: lives from the first trigger game (or manual start) until the restore after
/// the last game stops. Only touched while holding the engine gate.
/// </summary>
internal sealed class BoostSession
{
    /// <summary>Running trigger-game processes, by PID.</summary>
    public Dictionary<int, GameEntry> Games { get; } = new();

    public bool Manual { get; set; }

    /// <summary>Applied tweaks in apply order; restored in reverse.</summary>
    public List<AppliedTweak> Applied { get; } = new();

    public bool HasHolders => Games.Count > 0 || Manual;

    public IReadOnlyList<GameEntry> ActiveGames() => Games.Values.Distinct().ToList();
}
