using System.IO;
using System.Text;

namespace HezbClean.Core.LinkGuard;

public sealed record LinkLogEntry(DateTime Time, LinkRisk Risk, string Action, string Url);

/// <summary>Local history of checked links (logs/link-guard.log, tab-separated, newest last).</summary>
public static class LinkGuardLog
{
    private const int MaxLines = 2000;

    public static string FilePath => Path.Combine(AppRoot.Logs, "link-guard.log");

    /// <param name="action">"opened", "blocked", "opened-anyway", "error".</param>
    public static void Write(LinkVerdict verdict, string action)
    {
        try
        {
            Directory.CreateDirectory(AppRoot.Logs);
            var url = verdict.Url.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            File.AppendAllText(
                FilePath,
                $"{DateTime.Now:O}\t{verdict.Risk}\t{action}\t{url}{Environment.NewLine}",
                new UTF8Encoding(false));
            TrimIfLarge();
        }
        catch
        {
            // history is best-effort
        }
    }

    public static IReadOnlyList<LinkLogEntry> ReadRecent(int count)
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return Array.Empty<LinkLogEntry>();
            }

            return File.ReadLines(FilePath)
                .Select(Parse)
                .Where(entry => entry is not null)
                .Select(entry => entry!)
                .TakeLast(count)
                .Reverse()
                .ToList();
        }
        catch
        {
            return Array.Empty<LinkLogEntry>();
        }
    }

    private static LinkLogEntry? Parse(string line)
    {
        var parts = line.Split('\t');
        return parts.Length == 4 &&
               DateTime.TryParse(parts[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out var time) &&
               Enum.TryParse<LinkRisk>(parts[1], out var risk)
            ? new LinkLogEntry(time, risk, parts[2], parts[3])
            : null;
    }

    private static void TrimIfLarge()
    {
        var info = new FileInfo(FilePath);
        if (info.Length < 512 * 1024)
        {
            return;
        }

        var keep = File.ReadLines(FilePath).TakeLast(MaxLines / 2).ToList();
        File.WriteAllLines(FilePath, keep, new UTF8Encoding(false));
    }
}
