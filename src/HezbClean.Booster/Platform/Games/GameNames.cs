using System.Diagnostics;

namespace HezbClean.Booster.Platform.Games;

/// <summary>
/// A readable name for a game exe. Store folders are often ids ("32837" for FC Online under
/// Garena) and exe names are often generic ("launcher"); the exe's own product name is better.
/// </summary>
public static class GameNames
{
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "launcher", "game", "client", "app", "application", "setup", "main", "start", "play"
    };

    /// <param name="fallback">Name used when the exe carries no better one (folder or file name).</param>
    public static string For(string exePath, string? fallback = null)
    {
        var fileName = Path.GetFileNameWithoutExtension(exePath);
        var candidate = string.IsNullOrWhiteSpace(fallback) ? fileName : fallback.Trim();

        string? product = null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            // System and engine binaries carry a suite name ("Microsoft® Windows® Operating System"):
            // then the file description ("Notepad") is the better name.
            var productName = Clean(info.ProductName);
            if (productName is not null && IsSuiteName(productName))
            {
                productName = null;
            }

            product = productName ?? Clean(info.FileDescription);
        }
        catch
        {
            // unreadable version resource
        }

        if (product is not null && (IsWeak(candidate) || IsWeak(fileName) || candidate.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
        {
            return product;
        }

        return IsWeak(candidate) && !IsWeak(fileName) ? fileName : candidate;
    }

    /// <summary>Numbers-only ids and generic words say nothing about the game.</summary>
    private static bool IsWeak(string name)
        => string.IsNullOrWhiteSpace(name) || name.All(c => char.IsDigit(c) || c is '-' or '_' or '.') || Generic.Contains(name);

    private static bool IsSuiteName(string name)
        => name.Contains("Operating System", StringComparison.OrdinalIgnoreCase)
           || name.Contains("®")
           || name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)
           || name.Contains("Unreal Engine", StringComparison.OrdinalIgnoreCase)
           || name.Contains("Unity", StringComparison.OrdinalIgnoreCase);

    private static string? Clean(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 60 || IsWeak(text))
        {
            return null;
        }

        return text;
    }
}
