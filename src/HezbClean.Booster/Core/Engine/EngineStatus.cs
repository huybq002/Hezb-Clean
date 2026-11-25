namespace HezbClean.Booster.Core.Engine;

public enum EngineState { Idle, Boosting, GracePeriod }

/// <summary>Outcome of the last apply/restore of one tweak. <see cref="Error"/> is shown in the UI.</summary>
public sealed record TweakStatus(string TweakId, bool Applied, string? Error);

public sealed record EngineStatus(EngineState State, IReadOnlyList<string> ActiveGameNames,
    IReadOnlyList<TweakStatus> Tweaks, bool Manual)
{
    public static EngineStatus Idle { get; } = new(EngineState.Idle, [], [], false);
}
