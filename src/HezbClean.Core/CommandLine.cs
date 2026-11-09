using System.IO;

namespace HezbClean.Core;

public static class CommandLine
{
    /// <summary>
    /// Extracts the executable path from a command line such as a registry
    /// UninstallString or Run value. Environment variables are expanded. Returns
    /// null when no existing executable can be identified.
    /// </summary>
    public static string? TryExtractExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var candidate = Environment.ExpandEnvironmentVariables(command).Trim();
        if (candidate.StartsWith('"'))
        {
            var end = candidate.IndexOf('"', 1);
            return end > 1 ? candidate[1..end] : null;
        }

        // No quotes (e.g. C:\Program Files (x86)\Garena\...\uninst.exe /S):
        // try progressively longer space-separated prefixes until one exists.
        var parts = candidate.Split(' ');
        for (var length = parts.Length; length >= 1; length--)
        {
            var joined = string.Join(' ', parts.Take(length));
            if (File.Exists(joined) || Directory.Exists(joined))
            {
                return joined;
            }
        }

        return null;
    }

    /// <summary>
    /// Like <see cref="TryExtractExecutable"/> but also returns a best-effort path
    /// for executables that no longer exist (first quoted token, or first token
    /// ending in a known executable extension). Used to detect orphaned entries.
    /// </summary>
    public static string? TryExtractExecutableAllowMissing(string command)
    {
        var existing = TryExtractExecutable(command);
        if (existing is not null)
        {
            return existing;
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var candidate = Environment.ExpandEnvironmentVariables(command).Trim();
        if (candidate.StartsWith('"'))
        {
            var end = candidate.IndexOf('"', 1);
            return end > 1 ? candidate[1..end] : null;
        }

        foreach (var extension in new[] { ".exe", ".com", ".bat", ".cmd", ".vbs", ".js", ".ps1", ".scr" })
        {
            var index = candidate.IndexOf(extension, StringComparison.OrdinalIgnoreCase);
            if (index > 0)
            {
                var path = candidate[..(index + extension.Length)];
                return Path.IsPathRooted(path) ? path : null;
            }
        }

        return null;
    }
}
