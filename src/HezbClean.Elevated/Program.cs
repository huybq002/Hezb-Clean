using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using HezbClean.Core.Admin;
using Microsoft.Win32;

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: HezbClean.Elevated <job.json>");
    return 2;
}

var root = Environment.GetEnvironmentVariable("HEZB_CLEAN_ROOT");
if (string.IsNullOrWhiteSpace(root))
{
    root = @"H:\HezbClean";
}

var jobsRoot = Path.Combine(root, "jobs");
Directory.CreateDirectory(jobsRoot);
Directory.CreateDirectory(Path.Combine(root, "logs"));

var jobPath = Path.GetFullPath(args[0]);
var expectedRoot = Path.GetFullPath(jobsRoot) + Path.DirectorySeparatorChar;

if (!jobPath.StartsWith(expectedRoot, StringComparison.OrdinalIgnoreCase) ||
    !jobPath.EndsWith(".job.json", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("invalid job path");
    return 3;
}

var resultPath = jobPath[..^".job.json".Length] + ".result.json";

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
    foreach (var request in job!.Operations)
    {
        log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {request.Operation}");
        var operationResult = RunOperation(request, log);
        results.Add(operationResult);
        log.AppendLine(operationResult.Success ? "  => ok" : "  => " + operationResult.Message);

        try
        {
            File.AppendAllText(
                Path.Combine(root, "logs", "admin-helper.log"),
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

var finalResult = new AdminJobResult(job.JobId, results.All(result => result.Success), results, log.ToString());
WriteResult(resultPath, finalResult);

try
{
    File.AppendAllText(
        Path.Combine(root, "logs", "admin-helper.log"),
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
            return RunProcess("dism", "/online /cleanup-image /analyzecomponentstore", request.Operation, log, 15);
        case AdminOperation.DismCleanup:
            return RunProcess(
                "dism",
                request.ResetBase
                    ? "/online /cleanup-image /startcomponentcleanup /resetbase"
                    : "/online /cleanup-image /startcomponentcleanup",
                request.Operation,
                log,
                45);
        case AdminOperation.DiskCleanup:
            return RunDiskCleanup(log);
        case AdminOperation.DeleteWindowsLeftovers:
            return DeleteWindowsLeftovers(log);
        default:
            return new AdminOperationResult(request.Operation, false, "unsupported operation", string.Empty);
    }
}

static AdminOperationResult RunProcess(string fileName, string arguments, AdminOperation operation, StringBuilder log, int timeoutMinutes)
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
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!process.WaitForExit(1000))
        {
            if (stopwatch.Elapsed.TotalMinutes >= timeoutMinutes)
            {
                process.Kill(entireProcessTree: true);
                log.AppendLine($"{fileName} timed out after {timeoutMinutes} minutes and was terminated");
                return new AdminOperationResult(operation, false, $"timeout after {timeoutMinutes} minutes", output.ToString());
            }
        }

        output.Append(stdoutTask.Result);
        output.Append(stderrTask.Result);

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

static AdminOperationResult RunDiskCleanup(StringBuilder log)
{
    const string cacheKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";
    var wanted = new[]
    {
        "Update Cleanup",
        "Delivery Optimization Files",
        "Temporary Files",
        "System error memory dump files",
        "System error minidump files",
        "Windows Error Reporting Files",
        "Setup Log Files",
        "Windows Upgrade Log Files",
        "Thumbnail Cache"
    };

    try
    {
        using var key = Registry.LocalMachine.OpenSubKey(cacheKey, writable: true);
        if (key is null)
        {
            return new AdminOperationResult(AdminOperation.DiskCleanup, false, "volume caches key missing", string.Empty);
        }

        foreach (var subKeyName in key.GetSubKeyNames())
        {
            using var subKey = key.OpenSubKey(subKeyName, writable: true);
            subKey?.SetValue("StateFlags0001", 0, RegistryValueKind.DWord);
        }

        foreach (var name in wanted)
        {
            using var subKey = key.OpenSubKey(name, writable: true);
            subKey?.SetValue("StateFlags0001", 2, RegistryValueKind.DWord);
        }
    }
    catch (Exception exception)
    {
        log.AppendLine(exception.ToString());
        return new AdminOperationResult(AdminOperation.DiskCleanup, false, exception.Message, string.Empty);
    }

    try
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cleanmgr.exe"),
            Arguments = "/sagerun:1",
            UseShellExecute = false,
            CreateNoWindow = true
        });

        if (process is null)
        {
            return new AdminOperationResult(AdminOperation.DiskCleanup, false, "failed to start cleanmgr", string.Empty);
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!process.WaitForExit(1000))
        {
            if (stopwatch.Elapsed.TotalMinutes >= 20)
            {
                process.Kill(entireProcessTree: true);
                log.AppendLine("cleanmgr timed out after 20 minutes and was terminated");
                return new AdminOperationResult(AdminOperation.DiskCleanup, false, "timeout after 20 minutes", string.Empty);
            }
        }

        log.AppendLine($"cleanmgr exit={process.ExitCode}");
        return new AdminOperationResult(
            AdminOperation.DiskCleanup,
            process.ExitCode == 0,
            process.ExitCode == 0 ? "ok" : $"exit={process.ExitCode}",
            string.Empty);
    }
    catch (Exception exception)
    {
        log.AppendLine(exception.ToString());
        return new AdminOperationResult(AdminOperation.DiskCleanup, false, exception.Message, string.Empty);
    }
}

static AdminOperationResult DeleteWindowsLeftovers(StringBuilder log)
{
    var targets = new[] { @"C:\$WinREAgent", @"C:\$SysReset" };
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
