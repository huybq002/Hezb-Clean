using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;

namespace HezbClean.Booster.Core.Tweaks;

public enum TweakCategory { Boost, Cooling, Network }
public enum TweakScope { Session, Persistent }
public enum RiskLevel { Low, Medium }
public enum RestoreResult { Restored, SkippedUserChanged, Failed }

/// <summary>Display strings: the App looks up keys "Tweak.{Id}.Title" / "Tweak.{Id}.Desc".</summary>
public sealed record TweakInfo(string Id, TweakCategory Category, TweakScope Scope,
    RiskLevel Risk, bool RequiresRestart);

public sealed record TweakSnapshot(string TweakId, string PayloadJson, string? UserSid);

public sealed record TweakContext(HardwareProfile Hardware, Settings Settings,
    IReadOnlyList<GameEntry> ActiveGames, string? ConsoleUserSid);

public interface ITweak
{
    TweakInfo Info { get; }
    bool IsApplicable(HardwareProfile hw);
    Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct);
    Task ApplyAsync(TweakContext ctx, CancellationToken ct);
    /// <summary>Compares current value with the applied one; different -> SkippedUserChanged, never overwrite.</summary>
    Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct);
}

/// <summary>Per-game persistent tweak (B2).</summary>
public interface IGameTweak
{
    TweakInfo Info { get; }
    Task ApplyForGameAsync(GameEntry game, CancellationToken ct);
    Task RemoveForGameAsync(GameEntry game, CancellationToken ct);
}
