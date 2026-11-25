using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Hardware;
using HezbClean.Booster.Platform.Games;

namespace HezbClean.Booster.Hosting;

public sealed record GameSuggestion(GameCandidate Game, IReadOnlyList<GameWarning> Warnings);

/// <summary>Scans launcher folders for games not yet on the list and attaches disk warnings to each.</summary>
public static class GameDiscovery
{
    public static IReadOnlyList<GameSuggestion> Find(Settings settings)
    {
        var listed = settings.Games.Select(g => PathNormalizer.TryNormalize(g.ExePath))
            .Where(n => n is not null).Select(n => n!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = new GameScanner(GameScanner.DefaultRoots()).Scan(listed);

        var drives = new Dictionary<char, DriveFacts>();
        DriveFacts Facts(char letter)
        {
            letter = char.ToUpperInvariant(letter);
            if (drives.TryGetValue(letter, out var cached)) return cached;
            double free = 100;
            try
            {
                var info = new DriveInfo(letter.ToString());
                if (info.IsReady && info.TotalSize > 0) free = info.AvailableFreeSpace * 100.0 / info.TotalSize;
            }
            catch { }

            return drives[letter] = new DriveFacts(letter + ":", HardwareScanner.IsHddDrive(letter), free);
        }

        var fixedLetters = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name[0]).ToList();

        return candidates.Select(c =>
        {
            var letter = Path.GetPathRoot(c.ExePath)?.FirstOrDefault() ?? 'C';
            var warnings = GameAdvisor.Evaluate(Facts(letter),
                fixedLetters.Where(l => char.ToUpperInvariant(l) != char.ToUpperInvariant(letter)).Select(Facts));
            return new GameSuggestion(c, warnings);
        }).ToList();
    }

    /// <summary>Warnings for a game already on the list (shown next to it).</summary>
    public static IReadOnlyList<GameWarning> WarningsFor(string exePath)
    {
        try
        {
            var letter = char.ToUpperInvariant(Path.GetPathRoot(exePath)![0]);
            DriveFacts Facts(char l)
            {
                var info = new DriveInfo(l.ToString());
                var free = info.IsReady && info.TotalSize > 0 ? info.AvailableFreeSpace * 100.0 / info.TotalSize : 100;
                return new DriveFacts(l + ":", HardwareScanner.IsHddDrive(l), free);
            }

            var others = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady
                                                          && char.ToUpperInvariant(d.Name[0]) != letter)
                .Select(d => Facts(d.Name[0]));
            return GameAdvisor.Evaluate(Facts(letter), others);
        }
        catch
        {
            return [];
        }
    }
}
