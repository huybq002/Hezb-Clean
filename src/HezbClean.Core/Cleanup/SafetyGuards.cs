using System.IO;

namespace HezbClean.Core.Cleanup;

public static class SafetyGuards
{
    public static bool IsProtectedPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            var driveRoot = Path.GetPathRoot(full)?
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (!string.IsNullOrWhiteSpace(driveRoot) &&
                string.Equals(full, driveRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return NormalizedProtectedPaths.Value.Contains(full);
        }
        catch
        {
            return true;
        }
    }

    public static bool IsUnder(string path, string root)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var fullRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // Known folders do not change during the process lifetime: resolve and
    // normalize them once instead of on every IsProtectedPath call.
    private static readonly Lazy<HashSet<string>> NormalizedProtectedPaths = new(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var protectedPath in ProtectedPaths())
        {
            if (string.IsNullOrWhiteSpace(protectedPath))
            {
                continue;
            }

            try
            {
                set.Add(Path.GetFullPath(protectedPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            catch
            {
                // an unresolvable known folder cannot match any real path
            }
        }

        return set;
    });

    private static IEnumerable<string> ProtectedPaths()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(user, "Downloads");
        yield return Path.Combine(user, "OneDrive");
        yield return Path.Combine(user, ".ssh");
    }
}
