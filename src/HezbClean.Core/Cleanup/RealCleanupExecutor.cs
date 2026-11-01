using System.Diagnostics;
using System.IO;
using HezbClean.Core.Admin;
using HezbClean.Core.Interfaces;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

namespace HezbClean.Core.Cleanup;

public sealed class RealCleanupExecutor : ICleanupExecutor
{
    private readonly RuleCatalog _rules;
    private readonly IAdminActionRunner? _adminRunner;
    private readonly AppSettings? _settings;

    public RealCleanupExecutor(RuleCatalog rules, IAdminActionRunner? adminRunner = null, AppSettings? settings = null)
    {
        _rules = rules;
        _adminRunner = adminRunner;
        _settings = settings;
    }

    public async Task<ExecutionReport> ExecuteAsync(
        CleanupPlan plan,
        IProgress<ExecutionProgress>? progress,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var steps = plan.Actions
            .Select(action => new ExecutionStep(action.Id, action.TitleKey, action.EstimatedBytes, StepStatus.Pending, null))
            .ToList();

        long freed = 0;
        var done = 0;
        var skipped = 0;
        var failed = 0;

        for (var index = 0; index < plan.Actions.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var action = plan.Actions[index];
            var rule = _rules.GetRule(action.CategoryId);

            steps[index] = steps[index] with { Status = StepStatus.Running };
            progress?.Report(new ExecutionProgress(index * 100d / plan.Actions.Count, action.Id, StepStatus.Running));

            string? messageKey;
            string? messageText = null;
            StepStatus status;

            if (action.IsPreview)
            {
                status = StepStatus.Skipped;
                messageKey = "Exec.SkipPreviewMessage";
            }
            else if (action.Kind.Equals("uninstall-store", StringComparison.OrdinalIgnoreCase))
            {
                // App actions carry their own target and command and must run even though the
                // "apps" category has no catalog rule, so they are dispatched before the
                // rule-null check below.
                var packageName = action.Targets?.FirstOrDefault() ?? action.Command ?? string.Empty;
                var result = await RunStoreUninstallAsync(packageName, cancellationToken).ConfigureAwait(false);

                if (result.Success)
                {
                    freed += action.EstimatedBytes;
                    status = StepStatus.Done;
                    messageKey = "Exec.DoneMessage";
                }
                else
                {
                    status = StepStatus.Failed;
                    messageKey = "Exec.AdminFailedMessage";
                    messageText = Truncate(result.Output, 220);
                }
            }
            else if (action.Kind.Equals("uninstall-win32", StringComparison.OrdinalIgnoreCase))
            {
                var installLocation = action.Targets is { Count: > 1 } ? action.Targets[1] : null;

                if (!string.IsNullOrWhiteSpace(installLocation))
                {
                    CloseProcessesUnder(installLocation);
                }

                var result = RunWin32Uninstall(action.Command ?? string.Empty, cancellationToken);

                if (!string.IsNullOrWhiteSpace(installLocation))
                {
                    await WaitForFolderRemovalAsync(installLocation, cancellationToken).ConfigureAwait(false);

                    if (Directory.Exists(installLocation))
                    {
                        result = new CommandResult(result.ExitCode, "app still present: " + installLocation);
                    }
                    else if (!result.Success)
                    {
                        result = new CommandResult(0, string.Empty);
                    }
                }

                if (result.Success)
                {
                    freed += action.EstimatedBytes;
                    status = StepStatus.Done;
                    messageKey = "Exec.DoneMessage";
                }
                else
                {
                    status = StepStatus.Failed;
                    messageKey = "Exec.AdminFailedMessage";
                    messageText = Truncate(result.Output, 220);
                }
            }
            else if (action.Kind.Equals("move", StringComparison.OrdinalIgnoreCase))
            {
                var target = action.Targets?.FirstOrDefault();
                var destination = action.Command;

                if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(destination))
                {
                    status = StepStatus.Failed;
                    messageKey = "Exec.MoveFailedMessage";
                    messageText = "missing target or destination";
                }
                else if (SafetyGuards.IsProtectedPath(target))
                {
                    status = StepStatus.Skipped;
                    messageKey = "Exec.SkipProtectedMessage";
                }
                else
                {
                    var moveSummary = SafeRelocator.MoveAndJunction(target, destination, cancellationToken);
                    if (moveSummary.Success)
                    {
                        freed += moveSummary.BytesMoved;
                        status = StepStatus.Done;
                        messageKey = "Exec.DoneMessage";
                    }
                    else
                    {
                        status = StepStatus.Failed;
                        messageKey = "Exec.MoveFailedMessage";
                        messageText = Truncate(moveSummary.Error ?? string.Empty, 220);
                    }
                }
            }
            else if (rule is null)
            {
                status = StepStatus.Failed;
                messageKey = "Exec.SkipMissingMessage";
            }
            else if (IsSystemFileTarget(rule, action))
            {
                // System memory-mapped files (hiberfil.sys, pagefile.sys, swapfile.sys)
                // are recreated by Windows whenever paging/hibernation is enabled, so
                // deleting them only frees space while the feature stays on. Turn the
                // feature off first, then remove the file, and report the result.
                var target = action.Targets?.FirstOrDefault() ?? _rules.ExpandRoots(rule).FirstOrDefault();

                if (string.IsNullOrWhiteSpace(target) || SafetyGuards.IsProtectedPath(target))
                {
                    status = StepStatus.Skipped;
                    messageKey = "Exec.SkipProtectedMessage";
                }
                else
                {
                    var summary = await RunSystemFileCleanupAsync(target, _adminRunner, cancellationToken)
                        .ConfigureAwait(false);

                    if (summary.Success)
                    {
                        freed += summary.BytesFreed;
                        status = StepStatus.Done;
                        messageKey = "Exec.DoneMessage";
                    }
                    else if (summary.WasCancelled)
                    {
                        status = StepStatus.Skipped;
                        messageKey = "Exec.Cancelled";
                        messageText = Truncate(summary.Error ?? string.Empty, 220);
                    }
                    else
                    {
                        status = StepStatus.Failed;
                        messageKey = "Exec.AdminFailedMessage";
                        messageText = Truncate(summary.Error ?? string.Empty, 220);
                    }
                }
            }
            else if (rule.RequiresAdmin)
            {
                if (rule.CategoryId.Equals("windows", StringComparison.OrdinalIgnoreCase) && _adminRunner is not null)
                {
                    var freeBefore = FreeBytesOnSystemDrive();
                    var adminResult = await _adminRunner
                        .RunAsync(BuildWindowsAdminJob(), cancellationToken)
                        .ConfigureAwait(false);
                    var freeAfter = FreeBytesOnSystemDrive();

                    if (freeBefore >= 0 && freeAfter >= 0 && freeAfter > freeBefore)
                    {
                        freed += freeAfter - freeBefore;
                    }

                    if (adminResult.Success)
                    {
                        status = StepStatus.Done;
                        messageKey = "Exec.AdminDoneMessage";
                    }
                    else
                    {
                        status = StepStatus.Failed;
                        messageKey = "Exec.AdminFailedMessage";
                        var failingOperation = adminResult.Operations.FirstOrDefault(result => !result.Success);
                        messageText = Truncate(
                            failingOperation is null ? adminResult.Log : failingOperation.Message,
                            220);
                    }
                }
                else
                {
                    status = StepStatus.Skipped;
                    messageKey = "Exec.SkipAdminMessage";
                }
            }
            else if (AnyProcessRunning(rule.ProcessGuards))
            {
                status = StepStatus.Skipped;
                messageKey = "Exec.SkipProcessMessage";
            }
            else
            {
                var roots = action.Targets is { Count: > 0 }
                    ? action.Targets.Where(target => IsTargetAllowed(rule, target)).ToList()
                    : _rules.ExpandRoots(rule);

                if (roots.Count == 0)
                {
                    status = StepStatus.Skipped;
                    messageKey = "Exec.SkipMissingMessage";
                }
                else
                {
                    var protectedRoot = false;
                    var actionFreed = 0L;
                    var relaunch = rule.CategoryId.Equals("browser", StringComparison.OrdinalIgnoreCase)
                        ? CloseBrowsers()
                        : new List<string>();

                    try
                    {
                        foreach (var root in roots)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            if (SafetyGuards.IsProtectedPath(root))
                            {
                                protectedRoot = true;
                                continue;
                            }

                            try
                            {
                                var summary = SafeFileDeleter.DeleteContents(root, rule.ExcludeNames, cancellationToken);
                                actionFreed += summary.BytesFreed;
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch
                            {
                                failed++;
                            }
                        }
                    }
                    finally
                    {
                        RelaunchBrowsers(relaunch);
                    }

                    freed += actionFreed;

                    if (protectedRoot && actionFreed == 0)
                    {
                        status = StepStatus.Skipped;
                        messageKey = "Exec.SkipProtectedMessage";
                    }
                    else
                    {
                        status = StepStatus.Done;
                        messageKey = "Exec.DoneMessage";
                    }
                }
            }

            if (status == StepStatus.Done)
            {
                done++;
            }
            else if (status == StepStatus.Skipped)
            {
                skipped++;
            }
            else if (status == StepStatus.Failed)
            {
                failed++;
            }

            steps[index] = steps[index] with { Status = status, MessageKey = messageKey, MessageText = messageText };
            progress?.Report(new ExecutionProgress((index + 1) * 100d / plan.Actions.Count, action.Id, status));

            await Task.Yield();
        }

        stopwatch.Stop();
        return new ExecutionReport(freed, done, skipped, failed, stopwatch.Elapsed, steps);
    }

    private static bool AnyProcessRunning(IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                {
                    return true;
                }
            }
            catch
            {
                // a failed process probe must not block cleanup
            }
        }

        return false;
    }

    private AdminJob BuildWindowsAdminJob()
    {
        return new AdminJob(
            $"win-{DateTime.Now:yyyyMMdd-HHmmss}",
            new AdminOperationRequest[]
            {
                new(AdminOperation.PowerCfgHibernateOff),
                new(AdminOperation.DeleteWindowsLeftovers),
                new(AdminOperation.DiskCleanup, TimeoutMinutes: _settings?.AdminDiskCleanupTimeoutMinutes),
                new(AdminOperation.DismAnalyze, TimeoutMinutes: _settings?.AdminDismAnalyzeTimeoutMinutes),
                new(AdminOperation.DismCleanup, ResetBase: true, TimeoutMinutes: _settings?.AdminDismCleanupTimeoutMinutes)
            });
    }

    private bool IsTargetAllowed(ScanRule rule, string target)
    {
        if (SafetyGuards.IsProtectedPath(target))
        {
            return false;
        }

        foreach (var root in _rules.ExpandRoots(rule))
        {
            if (PathEquals(target, root) || SafetyGuards.IsUnder(target, root))
            {
                return true;
            }
        }

        return false;
    }

    private static bool PathEquals(string left, string right)
    {
        try
        {
            var leftFull = Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rightFull = Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(leftFull, rightFull, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static long FreeBytesOnSystemDrive()
    {
        try
        {
            return new DriveInfo(Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").AvailableFreeSpace;
        }
        catch
        {
            return -1;
        }
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value ?? string.Empty;
        }

        var trimmed = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength] + "…";
    }

    private static List<string> CloseBrowsers()
    {
        var names = new[] { "chrome", "msedge", "coccoc", "browser" };
        var relaunch = new List<string>();

        foreach (var process in names.SelectMany(Process.GetProcessesByName))
        {
            try
            {
                var executable = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(executable))
                {
                    relaunch.Add(executable);
                }
            }
            catch
            {
                // module access may fail, closing still proceeds
            }

            try
            {
                process.CloseMainWindow();
            }
            catch
            {
                // already gone
            }
        }

        foreach (var process in names.SelectMany(Process.GetProcessesByName))
        {
            try
            {
                if (!process.WaitForExit(3000))
                {
                    process.Kill();
                }
            }
            catch
            {
                // already gone
            }
        }

        return relaunch.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void RelaunchBrowsers(IEnumerable<string> executables)
    {
        foreach (var executable in executables)
        {
            try
            {
                Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
            }
            catch
            {
                // relaunch is best-effort
            }
        }
    }

    private static async Task<CommandResult> RunStoreUninstallAsync(string packageName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(packageName) ||
            packageName.Any(character => !char.IsLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            return new CommandResult(-1, "invalid package name");
        }

        var script = $"$p = Get-AppxPackage | Where-Object {{ $_.PackageFullName -eq '{packageName}' }}; if ($null -eq $p) {{ exit 0 }}; Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop; if ($?) {{ exit 0 }} else {{ exit 1 }}";
        return await RunCommandAsync("powershell", $"-NoProfile -NonInteractive -Command \"{script}\"", cancellationToken)
            .ConfigureAwait(false);
    }

    private static CommandResult RunWin32Uninstall(string command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\n') || command.Contains('\r'))
        {
            return new CommandResult(-1, "invalid uninstall command");
        }

        if (!command.Contains(".exe", StringComparison.OrdinalIgnoreCase) &&
            !command.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            return new CommandResult(-1, "unsupported uninstall command");
        }

        var arguments = command;
        if (command.Contains("msiexec", StringComparison.OrdinalIgnoreCase) &&
            !command.Contains("/q", StringComparison.OrdinalIgnoreCase))
        {
            arguments += " /qn /norestart";
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{arguments}\"")
            {
                UseShellExecute = true,
                CreateNoWindow = true
            });

            if (process is null)
            {
                return new CommandResult(-1, "failed to start uninstaller");
            }

            while (!process.WaitForExit(1000))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return new CommandResult(process.ExitCode, string.Empty);
        }
        catch (Exception exception)
        {
            return new CommandResult(-1, exception.Message);
        }
    }

    private static void CloseProcessesUnder(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var executable = process.MainModule?.FileName;
                if (executable is null ||
                    !executable.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                process.CloseMainWindow();
                if (!process.WaitForExit(3000))
                {
                    process.Kill();
                }
            }
            catch
            {
                // closing is best-effort
            }
        }
    }

    private static async Task WaitForFolderRemovalAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 30 && Directory.Exists(path); attempt++)
        {
            await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsSystemFileTarget(ScanRule rule, CleanupAction action)
    {
        var target = action.Targets?.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(target))
        {
            target = rule.RootPatterns.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var name = Path.GetFileName(target);
        return name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(bool Success, bool WasCancelled, long BytesFreed, string? Error)>
        RunSystemFileCleanupAsync(string target, IAdminActionRunner? adminRunner, CancellationToken cancellationToken)
    {
        var freeBefore = FreeBytesOnSystemDrive();

        if (Path.GetFileName(target).Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase) &&
            adminRunner is not null)
        {
            // Windows removes hiberfil.sys itself once hibernation is off; a
            // direct delete always fails with access denied while the kernel
            // holds the file open. Turn the feature off through the elevated
            // helper instead.
            var result = await adminRunner.RunAsync(
                    new AdminJob(
                        $"hibernate-off-{DateTime.Now:yyyyMMdd-HHmmss}",
                        new[] { new AdminOperationRequest(AdminOperation.PowerCfgHibernateOff) }),
                    cancellationToken)
                .ConfigureAwait(false);

            var freeAfter = FreeBytesOnSystemDrive();
            var freed = freeBefore >= 0 && freeAfter >= 0 && freeAfter > freeBefore
                ? freeAfter - freeBefore
                : 0;

            if (result.Success && (!File.Exists(target) || freed > 0))
            {
                return (true, false, freed, null);
            }

            if (result.Success)
            {
                // powercfg reported success but Windows kept the file —
                // typically a running hypervisor holds hiberfil.sys even with
                // hibernation off.
                return (false, false, 0,
                    $"hibernation is off but Windows kept {Path.GetFileName(target)} (a hypervisor may hold the file)");
            }

            var failing = result.Operations.FirstOrDefault(operation => !operation.Success);
            return (false, false, 0,
                failing is null ? result.Log : $"{failing.Message} — {Truncate(failing.Output, 120)}");
        }

        // pagefile/swapfile (or no helper available): retry the direct delete and
        // report the real error instead of pretending it worked.
        var deleted = false;
        var error = (string?)null;

        for (var attempt = 0; attempt < 10 && !deleted; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return (false, true, 0, "cancelled");
            }

            try
            {
                if (!File.Exists(target))
                {
                    deleted = true;
                    break;
                }

                File.Delete(target);
                deleted = !File.Exists(target);
            }
            catch (Exception exception)
            {
                error = exception.Message;
                await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
            }
        }

        var finalFree = FreeBytesOnSystemDrive();
        var finalFreed = (freeBefore >= 0 && finalFree >= 0 && finalFree > freeBefore) ? finalFree - freeBefore : 0;

        if (deleted)
        {
            return (true, false, finalFreed, null);
        }

        return (false, false, 0, error ?? "system file is in use and could not be removed");
    }

    private static async Task<CommandResult> RunCommandAsync(string fileName, string arguments, CancellationToken cancellationToken)
    {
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
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            while (!process.WaitForExit(1000))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return new CommandResult(process.ExitCode, (stdout + stderr).Trim());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new CommandResult(-1, exception.Message);
        }
    }
}

public sealed record CommandResult(int ExitCode, string Output)
{
    public bool Success => ExitCode is 0 or 3010;
}
