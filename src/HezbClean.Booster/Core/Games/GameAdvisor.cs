namespace HezbClean.Booster.Core.Games;

public enum GameWarningKind { OnHdd, DriveFull }

public sealed record GameWarning(GameWarningKind Kind, string Drive, double FreePercent);

/// <summary>Facts about the drive a game sits on, gathered by the caller.</summary>
public sealed record DriveFacts(string Drive, bool? IsHdd, double FreePercent);

/// <summary>
/// Spec B15/B16: warn when a game sits on an HDD while an SSD with room exists, and when the game drive is under
/// 10% free. The app only advises; it never moves a game.
/// </summary>
public static class GameAdvisor
{
    public const double FullBelowPercent = 10;

    /// <param name="gameDrive">Drive holding the game.</param>
    /// <param name="otherDrives">Every other fixed drive.</param>
    /// <param name="gameSizeFits">Predicate: does this other drive have room for the game folder?</param>
    public static IReadOnlyList<GameWarning> Evaluate(DriveFacts gameDrive, IEnumerable<DriveFacts> otherDrives,
        Func<DriveFacts, bool>? gameSizeFits = null)
    {
        var warnings = new List<GameWarning>();
        if (gameDrive.IsHdd == true
            && otherDrives.Any(d => d.IsHdd == false && d.FreePercent >= FullBelowPercent && (gameSizeFits?.Invoke(d) ?? true)))
            warnings.Add(new GameWarning(GameWarningKind.OnHdd, gameDrive.Drive, gameDrive.FreePercent));

        if (gameDrive.FreePercent < FullBelowPercent)
            warnings.Add(new GameWarning(GameWarningKind.DriveFull, gameDrive.Drive, gameDrive.FreePercent));

        return warnings;
    }
}
