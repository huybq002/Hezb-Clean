using System.IO;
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

/// <param name="Paths">Targets for the threat-removal operations; ignored by the others.</param>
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

        if (job.Operations.Count == 0)
        {
            return "job has no operations";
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

        if (SafetyGuards.IsProtectedPath(path))
        {
            return "path is protected";
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows) && SafetyGuards.IsUnder(path, windows))
        {
            return "path is inside the Windows folder";
        }

        return null;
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
