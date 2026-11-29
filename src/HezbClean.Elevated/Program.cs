using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using HezbClean.Core;
using HezbClean.Core.Admin;

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: HezbClean.Elevated <job.json> [--root <data-root>]");
    return 2;
}

// ShellExecute elevation does not inherit the parent's process-level
// environment variables, so the UI passes its data root explicitly.
// Set it before touching AppRoot so every path resolves consistently.
for (var index = 1; index + 1 < args.Length; index++)
{
    if (args[index].Equals("--root", StringComparison.OrdinalIgnoreCase))
    {
        Environment.SetEnvironmentVariable(AppRoot.EnvVarName, args[index + 1], EnvironmentVariableTarget.Process);
        break;
    }
}

var jobsRoot = AppRoot.Jobs;
Directory.CreateDirectory(jobsRoot);
Directory.CreateDirectory(AppRoot.Logs);

var jobPath = Path.GetFullPath(args[0]);
var expectedRoot = Path.GetFullPath(jobsRoot) + Path.DirectorySeparatorChar;

if (!jobPath.StartsWith(expectedRoot, StringComparison.OrdinalIgnoreCase) ||
    !jobPath.EndsWith(".job.json", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("invalid job path");
    return 3;
}

var resultPath = jobPath[..^".job.json".Length] + ".result.json";
var progressPath = AdminProgressFile.PathFor(jobPath);
var cancelPath = AdminProgressFile.CancelPathFor(jobPath);
JobContext.CancelPath = cancelPath;

if (!IsElevated())
{
    WriteResult(resultPath, new AdminJobResult(string.Empty, false, Array.Empty<AdminOperationResult>(), "not elevated"));
    Console.Error.WriteLine("not elevated");
    return 4;
}

AdminJob? job;
try
{
    job = JsonSerializer.Deserialize<AdminJob>(File.ReadAllText(jobPath));
}
catch (Exception exception)
{
    WriteResult(resultPath, new AdminJobResult(string.Empty, false, Array.Empty<AdminOperationResult>(), exception.Message));
    return 5;
}

var validationError = AdminJobValidator.Validate(job);
if (validationError is not null)
{
    WriteResult(resultPath, new AdminJobResult(job?.JobId ?? string.Empty, false, Array.Empty<AdminOperationResult>(), validationError));
    Console.Error.WriteLine(validationError);
    return 6;
}

var log = new StringBuilder();
var results = new List<AdminOperationResult>();

try
{
    var total = job!.Operations.Count;
    for (var operationIndex = 0; operationIndex < total; operationIndex++)
    {
        var request = job.Operations[operationIndex];

        // The app asked to cancel (it cannot terminate this elevated process itself).
        if (File.Exists(cancelPath))
        {
            log.AppendLine($"cancelled before {request.Operation}");
            results.Add(new AdminOperationResult(request.Operation, false, "cancelled", string.Empty));
            break;
        }

        log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {request.Operation}");
        AdminProgressFile.Append(progressPath, AdminProgressFile.StartLine(operationIndex + 1, total, request.Operation));
        JobContext.BeginOperation(progressPath, operationIndex + 1, total, request.Operation);
        var operationResult = RunOperation(request, log);
        AdminProgressFile.Append(
            progressPath,
            AdminProgressFile.EndLine(operationIndex + 1, total, request.Operation, operationResult.Success, operationResult.Message));
        results.Add(operationResult);
        log.AppendLine(operationResult.Success ? "  => ok" : "  => " + operationResult.Message);

        try
        {
            File.AppendAllText(
                Path.Combine(AppRoot.Logs, "admin-helper.log"),
                $"[{DateTime.Now:HH:mm:ss}] {request.Operation} => {(operationResult.Success ? "ok" : operationResult.Message)}{Environment.NewLine}",
                new UTF8Encoding(false));
        }
        catch
        {
            // logging is best-effort
        }
    }
}
catch (Exception exception)
{
    log.AppendLine(exception.ToString());
    results.Add(new AdminOperationResult(AdminOperation.DiskCleanup, false, exception.Message, string.Empty));
}

var finalResult = new AdminJobResult(job!.JobId, results.All(result => result.Success), results, log.ToString());
WriteResult(resultPath, finalResult);

try
{
    File.AppendAllText(
        Path.Combine(AppRoot.Logs, "admin-helper.log"),
        $"=== {job.JobId} ==={Environment.NewLine}{log}{Environment.NewLine}",
        new UTF8Encoding(false));
}
catch
{
    // logging is best-effort
}

return 0;

static bool IsElevated()
{
    using var identity = WindowsIdentity.GetCurrent();
    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
}

static void WriteResult(string resultPath, AdminJobResult result)
{
    try
    {
        File.WriteAllText(resultPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    }
    catch
    {
        // best effort
    }
}

static AdminOperationResult RunOperation(AdminOperationRequest request, StringBuilder log)
{
    switch (request.Operation)
    {
        case AdminOperation.PowerCfgHibernateOff:
            return RunProcess("powercfg", "/h off", request.Operation, log, 2);
        case AdminOperation.DismAnalyze:
            return RunProcess("dism", "/online /cleanup-image /analyzecomponentstore", request.Operation, log, request.TimeoutMinutes ?? 15);
        case AdminOperation.DismCleanup:
            return RunProcess(
                "dism",
                request.ResetBase
                    ? "/online /cleanup-image /startcomponentcleanup /resetbase"
                    : "/online /cleanup-image /startcomponentcleanup",
                request.Operation,
                log,
                request.TimeoutMinutes ?? 45);
        case AdminOperation.DiskCleanup:
            return RunDiskCleanup(log, request.TimeoutMinutes ?? 20);
        case AdminOperation.DeleteWindowsLeftovers:
            return DeleteWindowsLeftovers(request.Paths, log);
        case AdminOperation.DefenderListThreats:
            return DefenderListThreats(log);
        case AdminOperation.DeleteThreatFiles:
            return DeleteThreatFiles(request.Paths ?? Array.Empty<string>(), log);
        case AdminOperation.DeleteAutorunValues:
            return DeleteAutorunValues(request.Paths ?? Array.Empty<string>(), log);
        default:
            return new AdminOperationResult(request.Operation, false, "unsupported operation", string.Empty);
    }
}

static AdminOperationResult RunProcess(
    string fileName,
    string arguments,
    AdminOperation operation,
    StringBuilder log,
    int timeoutMinutes,
    TimeSpan? idleLimit = null,
    IReadOnlyCollection<string>? relatedProcesses = null)
{
    var output = new StringBuilder();
    try
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = ProcessTools.ReadAllReportingPercentAsync(process.StandardOutput, JobContext.PercentReporter());
        var stderrTask = process.StandardError.ReadToEndAsync();

        // Wait until the process finishes, checking the app's cancel signal twice a
        // second. A limit (timeoutMinutes > 0) is only a safety net the job asked for;
        // 0 means run to completion.
        var limit = timeoutMinutes > 0 ? TimeSpan.FromMinutes(timeoutMinutes) : (TimeSpan?)null;
        var timedOut = false;
        var cancelled = false;
        var stalled = false;
        try
        {
            // With an idle limit the tool may run as long as it keeps working; it is only
            // stopped when it (and the processes doing work for it) show no activity.
            var processId = process.Id;
            Func<long>? activity = idleLimit is null
                ? null
                : () => ProcessTools.SampleActivity(processId, relatedProcesses);
            var outcome = ProcessTools.WaitForExitOrSignal(
                process, JobContext.CancelPath, limit, TimeSpan.FromSeconds(2), activity, idleLimit);
            timedOut = outcome == ProcessTools.WaitOutcome.TimedOut;
            cancelled = outcome == ProcessTools.WaitOutcome.Cancelled;
            stalled = outcome == ProcessTools.WaitOutcome.Stalled;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            log.AppendLine($"process wait failed: {exception.Message}");
        }

        if (timedOut || cancelled || stalled)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // the process may already have exited
            }

            // Do not wait indefinitely for descendants that inherited a pipe.
            process.WaitForExit(1000);
        }

        // Bound the pipe drain: a child that inherited the redirected handles
        // (e.g. DISM spawning TiWorker.exe) would otherwise keep ReadToEnd
        // blocked forever and hang the helper — and with it the app. Use one
        // shared deadline for both streams so cancellation cannot be extended
        // by a second stuck pipe.
        var drainDeadline = System.Diagnostics.Stopwatch.StartNew();
        var drainTimeout = TimeSpan.FromSeconds(15);
        AppendDrainedOutput(output, log, "stdout", stdoutTask, drainDeadline, drainTimeout);
        AppendDrainedOutput(output, log, "stderr", stderrTask, drainDeadline, drainTimeout);

        if (cancelled)
        {
            log.AppendLine($"{fileName} was cancelled by the app and terminated");
            return new AdminOperationResult(operation, false, "cancelled", output.ToString());
        }

        if (stalled)
        {
            var minutes = idleLimit!.Value.TotalMinutes;
            log.AppendLine($"{fileName} showed no activity for {minutes:0} minutes and was terminated");
            return new AdminOperationResult(operation, false, $"no activity for {minutes:0} minutes", output.ToString());
        }

        if (timedOut)
        {
            log.AppendLine($"{fileName} timed out after {timeoutMinutes} minutes and was terminated");
            return new AdminOperationResult(operation, false, $"timeout after {timeoutMinutes} minutes", output.ToString());
        }

        log.AppendLine($"{fileName} {arguments}");
        log.AppendLine(output.ToString());
        log.AppendLine($"exit={process.ExitCode}");

        return new AdminOperationResult(
            operation,
            process.ExitCode == 0,
            process.ExitCode == 0 ? "ok" : $"exit={process.ExitCode}",
            output.ToString());
    }
    catch (Exception exception)
    {
        log.AppendLine(exception.ToString());
        return new AdminOperationResult(operation, false, exception.Message, output.ToString());
    }
}

static AdminOperationResult RunDiskCleanup(StringBuilder log, int timeoutMinutes)
{
    // Unattended Disk Cleanup: "/sagerun" with a preset of safe handlers shows no dialog
    // waiting for a click ("/verylowdisk" ends on one). Instead of a fixed time limit, a
    // watchdog stops it only when cleanmgr, its children (dismhost) and the servicing
    // processes working for it (TiWorker, TrustedInstaller) stop doing any work.
    var cleanmgr = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cleanmgr.exe");
    try
    {
        var selected = HezbClean.Core.Cleanup.DiskCleanupPreset.Apply();
        log.AppendLine($"disk cleanup handlers: {string.Join(", ", selected)}");
        if (selected.Count == 0)
        {
            return new AdminOperationResult(AdminOperation.DiskCleanup, true, "no handlers to run", string.Empty);
        }

        return RunProcess(
            cleanmgr,
            HezbClean.Core.Cleanup.DiskCleanupPreset.Arguments,
            AdminOperation.DiskCleanup,
            log,
            timeoutMinutes,
            idleLimit: DiskCleanupIdleLimit,
            relatedProcesses: new[] { "dismhost", "TiWorker", "TrustedInstaller" });
    }
    finally
    {
        HezbClean.Core.Cleanup.DiskCleanupPreset.Clear();
    }
}

static void AppendDrainedOutput(
    StringBuilder output,
    StringBuilder log,
    string streamName,
    Task<string> streamTask,
    System.Diagnostics.Stopwatch deadline,
    TimeSpan drainTimeout)
{
    var remaining = drainTimeout - deadline.Elapsed;
    if (remaining <= TimeSpan.Zero || !streamTask.Wait(remaining))
    {
        output.Append($"<{streamName} not drained>");
        log.AppendLine($"{streamName} pipe was not drained before the deadline");
        return;
    }

    try
    {
        output.Append(streamTask.Result);
    }
    catch (Exception exception)
    {
        log.AppendLine($"{streamName} pipe drain failed: {exception.Message}");
    }
}

static AdminOperationResult DeleteWindowsLeftovers(IReadOnlyList<string>? only, StringBuilder log)
{
    // Paths (already validated) narrow the job to specific leftover folders.
    var targets = new[] { SystemPaths.WinReAgent, SystemPaths.SysReset }
        .Where(target => only is null || only.Count == 0 || only.Contains(target, StringComparer.OrdinalIgnoreCase))
        .ToArray();
    var deleted = 0;
    var missing = 0;
    var failed = 0;

    foreach (var target in targets)
    {
        if (!Directory.Exists(target))
        {
            missing++;
            continue;
        }

        try
        {
            Directory.Delete(target, true);
            deleted++;
            log.AppendLine($"deleted {target}");
        }
        catch (Exception exception)
        {
            failed++;
            log.AppendLine($"failed {target}: {exception.Message}");
        }
    }

    return new AdminOperationResult(
        AdminOperation.DeleteWindowsLeftovers,
        failed == 0,
        $"deleted={deleted} missing={missing} failed={failed}",
        log.ToString());
}

static AdminOperationResult DefenderListThreats(StringBuilder log)
{
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var (exitCode, stdout, stderr) = ProcessTools.RunCapturedAsync(
                "powershell",
                $"-NoProfile -NonInteractive -Command \"{HezbClean.Core.Security.DefenderClient.ThreatQueryScript}\"",
                timeout.Token,
                killOnCancel: true)
            .GetAwaiter()
            .GetResult();

        log.AppendLine($"Get-MpThreat exit={exitCode}");
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            log.AppendLine(stderr.Trim());
        }

        // Output carries only stdout: the caller parses it as JSON.
        return exitCode == 0
            ? new AdminOperationResult(AdminOperation.DefenderListThreats, true, "ok", stdout.Trim())
            : new AdminOperationResult(AdminOperation.DefenderListThreats, false, stderr.Trim(), string.Empty);
    }
    catch (Exception exception)
    {
        log.AppendLine(exception.ToString());
        return new AdminOperationResult(AdminOperation.DefenderListThreats, false, exception.Message, string.Empty);
    }
}

// Output format, one line per target: "ok|<target>" or "fail|<target>|<message>".
// Paths were already checked by AdminJobValidator; they are re-checked here
// right before use because the job file is user-writable.
static AdminOperationResult DeleteThreatFiles(IReadOnlyList<string> paths, StringBuilder log)
{
    var output = new StringBuilder();
    var failed = 0;

    foreach (var path in paths)
    {
        var error = AdminJobValidator.ValidateFilePath(path);
        if (error is null)
        {
            try
            {
                if (File.Exists(path))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    {
                        error = "not a regular file";
                    }
                    else
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                        File.Delete(path);
                    }
                }
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }
        }

        if (error is null)
        {
            output.AppendLine($"ok|{path}");
            log.AppendLine($"deleted {path}");
        }
        else
        {
            failed++;
            output.AppendLine($"fail|{path}|{error.Replace('\n', ' ').Replace('\r', ' ')}");
            log.AppendLine($"failed {path}: {error}");
        }
    }

    return new AdminOperationResult(
        AdminOperation.DeleteThreatFiles,
        failed == 0,
        $"deleted={paths.Count - failed} failed={failed}",
        output.ToString());
}

static AdminOperationResult DeleteAutorunValues(IReadOnlyList<string> values, StringBuilder log)
{
    var output = new StringBuilder();
    var failed = 0;

    foreach (var value in values)
    {
        string? error = null;
        var reference = HezbClean.Core.Security.RegistryValueRef.Parse(value);
        if (reference is null ||
            !HezbClean.Core.Security.HeuristicScanner.AllowedAutorunSubKeys.Contains(reference.SubKey, StringComparer.OrdinalIgnoreCase))
        {
            error = "not an autorun value";
        }
        else
        {
            try
            {
                var root = reference.IsMachineWide ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser;
                using var key = root.OpenSubKey(reference.SubKey, writable: true);
                key?.DeleteValue(reference.ValueName, throwOnMissingValue: false);
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }
        }

        if (error is null)
        {
            output.AppendLine($"ok|{value}");
            log.AppendLine($"deleted value {value}");
        }
        else
        {
            failed++;
            output.AppendLine($"fail|{value}|{error.Replace('\n', ' ').Replace('\r', ' ')}");
            log.AppendLine($"failed value {value}: {error}");
        }
    }

    return new AdminOperationResult(
        AdminOperation.DeleteAutorunValues,
        failed == 0,
        $"deleted={values.Count - failed} failed={failed}",
        output.ToString());
}

internal partial class Program
{
    /// <summary>How long Disk Cleanup may show no activity before it is considered stuck.</summary>
    internal static readonly TimeSpan DiskCleanupIdleLimit = TimeSpan.FromMinutes(5);
}

internal static class JobContext
{
    private static string _progressPath = string.Empty;
    private static int _index;
    private static int _total;
    private static AdminOperation _operation;

    /// <summary>The running job's cancel-signal file (see AdminProgressFile.CancelPathFor).</summary>
    public static string CancelPath { get; set; } = string.Empty;

    public static void BeginOperation(string progressPath, int index, int total, AdminOperation operation)
    {
        _progressPath = progressPath;
        _index = index;
        _total = total;
        _operation = operation;
    }

    /// <summary>
    /// Reporter for the output reader of the operation starting now (DISM prints a
    /// percentage). It is bound to this operation, so output read late (after a kill)
    /// is never attributed to the next one.
    /// </summary>
    public static Action<double> PercentReporter()
    {
        var path = _progressPath;
        var index = _index;
        var total = _total;
        var operation = _operation;
        return percent => AdminProgressFile.Append(path, AdminProgressFile.PercentLine(index, total, operation, percent));
    }
}
