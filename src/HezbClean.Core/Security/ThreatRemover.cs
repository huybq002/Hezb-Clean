using System.Diagnostics;
using System.IO;
using HezbClean.Core.Admin;
using Microsoft.Win32;

namespace HezbClean.Core.Security;

/// <summary>
/// Permanently deletes the threats the user selected: their files and, for
/// autorun entries, the Run/RunOnce value. Each target is first removed
/// without elevation; whatever needs administrator rights (HKLM values, files
/// the user cannot delete) is sent to the elevated helper in one job.
/// </summary>
public sealed class ThreatRemover
{
    private readonly IAdminActionRunner? _adminRunner;

    public ThreatRemover(IAdminActionRunner? adminRunner)
    {
        _adminRunner = adminRunner;
    }

    public Task<IReadOnlyList<ThreatRemovalResult>> RemoveAsync(
        IReadOnlyList<ThreatItem> threats,
        CancellationToken cancellationToken)
        => Task.Run(() => RemoveCoreAsync(threats, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<ThreatRemovalResult>> RemoveCoreAsync(
        IReadOnlyList<ThreatItem> threats,
        CancellationToken cancellationToken)
    {
        // Per threat: targets still pending elevation, and the first error seen.
        var pendingFiles = new Dictionary<ThreatItem, List<string>>();
        var pendingValues = new Dictionary<ThreatItem, RegistryValueRef>();
        var errors = new Dictionary<ThreatItem, string>();

        foreach (var threat in threats)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!threat.CanRemove)
            {
                errors[threat] = threat.BlockedReasonKey ?? "not removable";
                continue;
            }

            // Remove the autostart first so a killed process is not relaunched.
            if (threat.RegistryValue is { } value && !TryDeleteValue(value, out var valueError))
            {
                if (value.IsMachineWide || valueError == "access denied")
                {
                    pendingValues[threat] = value;
                }
                else
                {
                    errors[threat] = valueError!;
                }
            }

            foreach (var file in threat.FilesToDelete)
            {
                if (AdminJobValidator.ValidateFilePath(file) is { } invalid)
                {
                    errors.TryAdd(threat, $"{invalid}: {file}");
                    continue;
                }

                StopProcessesRunning(file);
                if (TryDeleteFile(file, out var fileError))
                {
                    continue;
                }

                if (fileError == "access denied")
                {
                    if (!pendingFiles.TryGetValue(threat, out var list))
                    {
                        pendingFiles[threat] = list = new List<string>();
                    }

                    list.Add(file);
                }
                else
                {
                    errors.TryAdd(threat, $"{fileError}: {file}");
                }
            }
        }

        if (pendingFiles.Count > 0 || pendingValues.Count > 0)
        {
            await RunElevatedAsync(pendingFiles, pendingValues, errors, cancellationToken).ConfigureAwait(false);
        }

        return threats
            .Select(threat => errors.TryGetValue(threat, out var error)
                ? new ThreatRemovalResult(threat, false, error)
                : new ThreatRemovalResult(threat, true, null))
            .ToList();
    }

    private async Task RunElevatedAsync(
        Dictionary<ThreatItem, List<string>> pendingFiles,
        Dictionary<ThreatItem, RegistryValueRef> pendingValues,
        Dictionary<ThreatItem, string> errors,
        CancellationToken cancellationToken)
    {
        if (_adminRunner is null)
        {
            foreach (var threat in pendingFiles.Keys.Concat(pendingValues.Keys))
            {
                errors.TryAdd(threat, "administrator rights required");
            }

            return;
        }

        var operations = new List<AdminOperationRequest>();
        var files = pendingFiles.Values.SelectMany(list => list).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var values = pendingValues.Values.Select(value => value.Serialize()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (values.Count > 0)
        {
            operations.Add(new AdminOperationRequest(AdminOperation.DeleteAutorunValues, Paths: values));
        }

        if (files.Count > 0)
        {
            operations.Add(new AdminOperationRequest(AdminOperation.DeleteThreatFiles, Paths: files));
        }

        var result = await _adminRunner
            .RunAsync(new AdminJob($"threats-{DateTime.Now:yyyyMMdd-HHmmss}", operations), cancellationToken)
            .ConfigureAwait(false);

        // The helper reports one "fail|target|message" line per target it could
        // not remove; anything not reported as failed was removed.
        var failures = ParseFailures(result);
        var jobFailed = !result.Success && failures.Count == 0;

        foreach (var (threat, value) in pendingValues)
        {
            var key = value.Serialize();
            if (failures.TryGetValue(key, out var message) || jobFailed)
            {
                errors.TryAdd(threat, message ?? FirstError(result));
            }
        }

        foreach (var (threat, list) in pendingFiles)
        {
            foreach (var file in list)
            {
                if (failures.TryGetValue(file, out var message) || jobFailed)
                {
                    errors.TryAdd(threat, $"{message ?? FirstError(result)}: {file}");
                }
            }
        }
    }

    /// <summary>Parses "fail|target|message" lines from the helper's operation output.</summary>
    public static Dictionary<string, string> ParseFailures(AdminJobResult result)
    {
        var failures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var operation in result.Operations)
        {
            foreach (var line in operation.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!line.StartsWith("fail|", StringComparison.Ordinal))
                {
                    continue;
                }

                // Registry targets contain one '|' themselves ("HKLM\...|Name").
                var lastBar = line.LastIndexOf('|');
                if (lastBar <= "fail|".Length)
                {
                    continue;
                }

                failures[line["fail|".Length..lastBar]] = line[(lastBar + 1)..];
            }
        }

        return failures;
    }

    private static string FirstError(AdminJobResult result)
        => result.Operations.FirstOrDefault(operation => !operation.Success)?.Message
           ?? (string.IsNullOrWhiteSpace(result.Log) ? "elevated removal failed" : result.Log.Trim());

    private static bool TryDeleteFile(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                // Already gone (deleted by the user or quarantined by Defender).
                return true;
            }

            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                error = "not a regular file";
                return false;
            }

            if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }

            File.Delete(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "access denied";
            return false;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private static bool TryDeleteValue(RegistryValueRef value, out string? error)
    {
        error = null;
        var root = value.IsMachineWide ? Registry.LocalMachine : Registry.CurrentUser;
        try
        {
            using var key = root.OpenSubKey(value.SubKey, writable: true);
            key?.DeleteValue(value.ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = "access denied";
            return false;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>Kills processes whose executable is the file about to be deleted.</summary>
    private static void StopProcessesRunning(string file)
    {
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                var image = ProcessTools.TryGetImagePath(process);
                if (image is not null && image.Equals(file, StringComparison.OrdinalIgnoreCase))
                {
                    ProcessTools.TryKill(process);
                    try
                    {
                        process.WaitForExit(3000);
                    }
                    catch
                    {
                        // already gone
                    }
                }
            }
        }
        finally
        {
            ProcessTools.DisposeAll(processes);
        }
    }
}
