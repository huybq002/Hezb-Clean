using HezbClean.Booster.Core.Configuration;

namespace HezbClean.Booster.Core.Games;

public sealed class GameMatcher(IEnumerable<GameEntry> games)
{
    private readonly List<(string Key, GameEntry Game)> _index = games
        .Select(g => (Key: PathNormalizer.TryNormalize(g.ExePath), Game: g))
        .Where(x => x.Key is not null)
        .Select(x => (x.Key!, x.Game))
        .ToList();

    public GameEntry? Match(string exePath)
    {
        var key = PathNormalizer.TryNormalize(exePath);
        if (key is null) return null;
        foreach (var (k, g) in _index)
            if (k == key) return g;
        return null;
    }
}
