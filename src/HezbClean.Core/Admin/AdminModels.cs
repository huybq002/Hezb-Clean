using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Security;

namespace HezbClean.Core.Admin;

public enum AdminOperation
{
    PowerCfgHibernateOff,
    DiskCleanup,
    DismAnalyze,
    DismCleanup,
    DeleteWindowsLeftovers,

    /// <summary>Runs <see cref="DefenderClient.ThreatQueryScript"/>; the JSON is returned in Output.</summary>
    DefenderListThreats,

    /// <summary>Deletes the files in <see cref="AdminOperationRequest.Paths"/> (threat removal).</summary>
    DeleteThreatFiles,

    /// <summary>Deletes Run/RunOnce values; Paths hold <see cref="RegistryValueRef.Serialize"/> strings.</summary>
    DeleteAutorunValues
}

/// <param name="Paths">Targets for the threat-removal operations and, optionally, the leftover folders
/// <see cref="AdminOperation.DeleteWindowsLeftovers"/> is limited to; ignored by the others.</param>
public sealed record AdminOperationRequest(
    AdminOperation Operation,
    bool ResetBase = false,
    int? TimeoutMinutes = null,
    IReadOnlyList<string>? Paths = null);

public sealed record AdminJob(string JobId, IReadOnlyList<AdminOperationRequest> Operations);

public sealed record AdminOperationResult(AdminOperation Operation, bool Success, string Message, string Output);

public sealed record AdminJobResult(
    string JobId,
    bool Success,
    IReadOnlyList<AdminOperationResult> Operations,
    string Log);

public interface IAdminActionRunner
{
    Task<AdminJobResult> RunAsync(AdminJob job, CancellationToken cancellationToken);
}

public static class AdminJobValidator
{
    public const int MaxPathsPerOperation = 500;

    public static string? Validate(AdminJob? job)
    {
        if (job is null)
        {
            return "job is null";
        }

        if (string.IsNullOrWhiteSpace(job.JobId))
        {
            return "job id is empty";
        }

        if (job.JobId.Any(character => !char.IsLetterOrDigit(character) && character is not ('-' or '_')))
        {
            return "job id contains invalid characters";
        }

        if (job.Operations is null || job.Operations.Count == 0)
        {
            return "job has no operations";
        }

        if (job.Operations.Any(request => request is null))
        {
            return "job contains a null operation";
        }

        if (job.Operations.Any(request => !Enum.IsDefined(typeof(AdminOperation), request.Operation)))
        {
            return "job contains an unsupported operation";
        }

        foreach (var request in job.Operations)
        {
            var error = request.Operation switch
            {
                AdminOperation.DeleteThreatFiles => ValidateFilePaths(request.Paths),
                AdminOperation.DeleteAutorunValues => ValidateAutorunValues(request.Paths),
                AdminOperation.DeleteWindowsLeftovers => ValidateLeftoverPaths(request.Paths),
                _ => null
            };

            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// The job file lives in a user-writable folder, so the elevated helper must
    /// never trust its targets: only plain, fully qualified file paths outside
    /// Windows and outside known/protected folders are accepted.
    /// </summary>
    public static string? ValidateFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return "path must be fully qualified";
        }

        if (path.IndexOfAny(new[] { '*', '?', '\n', '\r' }) >= 0 || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "path contains invalid characters or is a network/device path";
        }

        if (IsRestricted(path) is { } restricted)
        {
            return restricted;
        }

        // The job file is user-writable, so lexical checks are not enough: a
        // junction/symlink ancestor or an 8.3 short name can alias a protected
        // folder. Reject reparse points and re-check the resolved long path.
        if (HasReparsePointAncestor(path))
        {
            return "path goes through a junction or reparse point";
        }

        var resolved = ResolveLongPath(path);
        if (resolved is null)
        {
            return "path could not be resolved";
        }

        return string.Equals(resolved, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            ? null
            : IsRestricted(resolved);
    }

    private static string? IsRestricted(string path)
    {
        if (SafetyGuards.IsProtectedPath(path))
        {
            return "path is protected";
        }

        foreach (var root in RestrictedSubtrees())
        {
            if (!string.IsNullOrWhiteSpace(root) && SafetyGuards.IsUnder(path, root))
            {
                return "path is inside a protected system folder";
            }
        }

        return null;
    }

    private static IEnumerable<string> RestrictedSubtrees()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(user))
        {
            yield return Path.Combine(user, ".ssh");
        }
    }

    private static bool HasReparsePointAncestor(string path)
    {
        try
        {
            var current = Path.GetFullPath(path);
            while (!string.IsNullOrEmpty(current))
            {
                if ((File.Exists(current) || Directory.Exists(current)) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }

                current = Path.GetDirectoryName(current);
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Expands 8.3 short names of the deepest existing ancestor; the rest is appended as-is.</summary>
    private static string? ResolveLongPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!OperatingSystem.IsWindows())
            {
                return full;
            }

            var existing = full;
            var tail = string.Empty;
            while (!string.IsNullOrEmpty(existing) && !File.Exists(existing) && !Directory.Exists(existing))
            {
                tail = Path.Combine(Path.GetFileName(existing), tail);
                existing = Path.GetDirectoryName(existing);
            }

            if (string.IsNullOrEmpty(existing))
            {
                return full;
            }

            var buffer = new StringBuilder(1024);
            var length = GetLongPathName(existing, buffer, buffer.Capacity);
            if (length == 0 || length > buffer.Capacity)
            {
                return null;
            }

            return Path.GetFullPath(Path.Combine(buffer.ToString(), tail));
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetLongPathNameW", SetLastError = true)]
    private static extern int GetLongPathName(string shortPath, StringBuilder longPath, int bufferLength);

    /// <summary>Optional filter for DeleteWindowsLeftovers: only the two known folders are allowed.</summary>
    private static string? ValidateLeftoverPaths(IReadOnlyList<string>? paths)
    {
        if (paths is null)
        {
            return null;
        }

        var allowed = new[] { SystemPaths.WinReAgent, SystemPaths.SysReset };
        return paths.All(path => allowed.Contains(path, StringComparer.OrdinalIgnoreCase))
            ? null
            : "path is not a Windows leftover folder";
    }

    private static string? ValidateFilePaths(IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Count == 0 || paths.Count > MaxPathsPerOperation)
        {
            return "invalid path count";
        }

        foreach (var path in paths)
        {
            if (ValidateFilePath(path) is { } error)
            {
                return $"{error}: {path}";
            }
        }

        return null;
    }

    private static string? ValidateAutorunValues(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0 || values.Count > MaxPathsPerOperation)
        {
            return "invalid value count";
        }

        foreach (var value in values)
        {
            var reference = RegistryValueRef.Parse(value);
            if (reference is null ||
                !(reference.Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase) ||
                  reference.Hive.Equals("HKCU", StringComparison.OrdinalIgnoreCase)) ||
                !HeuristicScanner.AllowedAutorunSubKeys.Contains(reference.SubKey, StringComparer.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(reference.ValueName))
            {
                return $"registry value is not an autorun entry: {value}";
            }
        }

        return null;
    }
}
