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

    public RealCleanupExecutor(RuleCatalog rules, IAdminActionRunner? adminRunner = null)
    {
        _rules = rules;
        _adminRunner = adminRunner;
    }

    public Task<ExecutionReport> ExecuteAsync(
        CleanupPlan plan,
        IProgress<ExecutionProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Deleting, moving and waiting on uninstallers is blocking I/O; run the
        // whole plan on the thread pool so the caller's (UI) thread stays free.
        return Task.Run(() => ExecuteCoreAsync(plan, progress, cancellationToken), cancellationToken);
    }

    private async Task<ExecutionReport> ExecuteCoreAsync(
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
        var cancelled = false;

        for (var index = 0; index < plan.Actions.Count; index++)
        {
            // Stopped: what already ran is real (files are gone), so return a report of it
            // instead of throwing; the steps that did not run are marked skipped.
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                skipped += MarkStopped(steps, index);
                break;
            }

            var action = plan.Actions[index];

            steps[index] = steps[index] with { Status = StepStatus.Running };
            progress?.Report(new ExecutionProgress(index * 100d / plan.Actions.Count, action.Id, StepStatus.Running));

            // Multi-operation steps (Windows cleanup) report each operation as it
            // starts and ends; the overall percent moves inside the step's share.
            var stepIndex = index;
            var lastFinishedOperation = 0;
            var subStepProgress = progress is null
                ? null
                : new InlineProgress<AdminOperationProgress>(sub =>
                {
                    // A late percentage of an operation that already ended (its output was
                    // still being read) must not move the progress backwards.
                    if (sub.Finished)
                    {
                        lastFinishedOperation = Math.Max(lastFinishedOperation, sub.Index);
                    }
                    else if (sub.Index <= lastFinishedOperation)
                    {
                        return;
                    }

                    var within = sub.Finished ? 1d : (sub.Percent ?? 0d) / 100d;
                    var fraction = (sub.Index - 1 + within) / Math.Max(1, sub.Total);
                    progress.Report(new ExecutionProgress(
                        (stepIndex + fraction) * 100d / plan.Actions.Count,
                        action.Id,
                        StepStatus.Running,
                        sub));
                });

            StepOutcome outcome;
            try
            {
                outcome = await RunActionAsync(action, cancellationToken, subStepProgress).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                skipped += MarkStopped(steps, index);
                progress?.Report(new ExecutionProgress(index * 100d / plan.Actions.Count, action.Id, StepStatus.Skipped));
                break;
            }
            catch (Exception exception)
            {
                outcome = Fail("Exec.AdminFailedMessage", exception.Message);
            }

            freed += outcome.Freed;
            failed += outcome.ExtraFailures;
            switch (outcome.Status)
            {
                case StepStatus.Done:
                    done++;
                    break;
                case StepStatus.Skipped:
                    skipped++;
                    break;
                case StepStatus.Failed:
                    failed++;
                    break;
            }

            steps[index] = steps[index] with
            {
                Status = outcome.Status,
                MessageKey = outcome.MessageKey,
                MessageText = outcome.MessageText
            };
            progress?.Report(new ExecutionProgress((index + 1) * 100d / plan.Actions.Count, action.Id, outcome.Status));
        }

        stopwatch.Stop();
        return new ExecutionReport(freed, done, skipped, failed, stopwatch.Elapsed, steps, cancelled);
    }

    /// <summary>Marks the step at <paramref name="from"/> and all later ones as stopped; returns how many.</summary>
    private static int MarkStopped(List<ExecutionStep> steps, int from)
    {
        for (var index = from; index < steps.Count; index++)
        {
            steps[index] = steps[index] with { Status = StepStatus.Skipped, MessageKey = "Exec.Cancelled", MessageText = null };
        }

        return steps.Count - from;
    }

    /// <summary>Result of one plan step.</summary>
    /// <param name="ExtraFailures">Failures inside a step that still completed (per-root delete errors).</param>
    private readonly record struct StepOutcome(
        StepStatus Status,
        string MessageKey,
        string? MessageText = null,
        long Freed = 0,
        int ExtraFailures = 0);

    private static StepOutcome Skip(string messageKey, string? messageText = null)
        => new(StepStatus.Skipped, messageKey, messageText);

    private static StepOutcome Fail(string messageKey, string? messageText = null)
        => new(StepStatus.Failed, messageKey, messageText is null ? null : Truncate(messageText, 220));

    private static StepOutcome Done(long freed, string messageKey = "Exec.DoneMessage")
        => new(StepStatus.Done, messageKey, null, freed);

    private Task<StepOutcome> RunActionAsync(
        CleanupAction action,
        CancellationToken cancellationToken,
        IProgress<AdminOperationProgress>? subSteps = null)
    {
        if (action.IsPreview)
        {
            return Task.FromResult(Skip("Exec.SkipPreviewMessage"));
        }

        // App and move actions carry their own target and command and must run even
        // though their category has no catalog rule, so they are dispatched before
        // the rule lookup.
        if (action.Kind.Equals("uninstall-store", StringComparison.OrdinalIgnoreCase))
        {
            return UninstallStoreAsync(action, cancellationToken);
        }

        if (action.Kind.Equals("uninstall-win32", StringComparison.OrdinalIgnoreCase))
        {
            return UninstallWin32Async(action, cancellationToken);
        }

        if (action.Kind.Equals("move", StringComparison.OrdinalIgnoreCase))
        {
            return MoveAsync(action, cancellationToken);
        }

        var rule = _rules.GetRule(action.CategoryId);
        if (rule is null)
        {
            return Task.FromResult(Fail("Exec.SkipMissingMessage"));
        }

        if (IsSystemFileTarget(rule, action))
        {
            return CleanSystemFileAsync(rule, action, cancellationToken);
        }

        if (rule.RequiresAdmin)
        {
            // Only the aggregate "admin" action runs the full job (DISM, hibernate,
            // disk cleanup). A per-target item deletes just its own folder.
            return action.Kind.Equals("admin", StringComparison.OrdinalIgnoreCase)
                ? RunAdminCleanupAsync(rule, cancellationToken, subSteps)
                : RunAdminTargetCleanupAsync(rule, action, cancellationToken);
        }

        if (AnyProcessRunning(rule.ProcessGuards))
        {
            return Task.FromResult(Skip("Exec.SkipProcessMessage"));
        }

        return Task.FromResult(DeleteContents(rule, action, cancellationToken));
    }

    private static async Task<StepOutcome> UninstallStoreAsync(CleanupAction action, CancellationToken cancellationToken)
    {
        var packageName = action.Targets?.FirstOrDefault() ?? action.Command ?? string.Empty;
        var result = await RunStoreUninstallAsync(packageName, cancellationToken).ConfigureAwait(false);

        return result.Success
            ? Done(action.EstimatedBytes)
            : Fail("Exec.AdminFailedMessage", result.Output);
    }

    private static async Task<StepOutcome> UninstallWin32Async(CleanupAction action, CancellationToken cancellationToken)
    {
        var installLocation = action.Targets is { Count: > 1 } ? action.Targets[1] : null;

        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            CloseProcessesUnder(installLocation);
        }

        var result = await RunWin32UninstallAsync(action.Command ?? string.Empty, cancellationToken)
            .ConfigureAwait(false);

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

        return result.Success
            ? Done(action.EstimatedBytes)
            : Fail("Exec.AdminFailedMessage", result.Output);
    }

    private static async Task<StepOutcome> MoveAsync(CleanupAction action, CancellationToken cancellationToken)
    {
        var target = action.Targets?.FirstOrDefault();
        var destination = action.Command;

        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(destination))
        {
            return Fail("Exec.MoveFailedMessage", "missing target or destination");
        }

        if (SafetyGuards.IsProtectedPath(target))
        {
            return Skip("Exec.SkipProtectedMessage");
        }

        var moveSummary = await SafeRelocator.MoveAndJunctionAsync(target, destination, cancellationToken)
            .ConfigureAwait(false);

        return moveSummary.Success
            ? Done(moveSummary.BytesMoved)
            : Fail("Exec.MoveFailedMessage", moveSummary.Error ?? string.Empty);
    }

    private async Task<StepOutcome> CleanSystemFileAsync(ScanRule rule, CleanupAction action, CancellationToken cancellationToken)
    {
        // System memory-mapped files (hiberfil.sys, pagefile.sys, swapfile.sys)
        // are recreated by Windows whenever paging/hibernation is enabled, so
        // deleting them only frees space while the feature stays on. Turn the
        // feature off first, then remove the file, and report the result.
        var target = action.Targets?.FirstOrDefault() ?? _rules.ExpandRoots(rule).FirstOrDefault();

        if (string.IsNullOrWhiteSpace(target) || SafetyGuards.IsProtectedPath(target))
        {
            return Skip("Exec.SkipProtectedMessage");
        }

        var summary = await RunSystemFileCleanupAsync(target, _adminRunner, cancellationToken)
            .ConfigureAwait(false);

        if (summary.Success)
        {
            return Done(summary.BytesFreed);
        }

        return summary.WasCancelled
            ? Skip("Exec.Cancelled", Truncate(summary.Error ?? string.Empty, 220))
            : Fail("Exec.AdminFailedMessage", summary.Error ?? string.Empty);
    }

    private async Task<StepOutcome> RunAdminCleanupAsync(
        ScanRule rule,
        CancellationToken cancellationToken,
        IProgress<AdminOperationProgress>? subSteps)
    {
        if (!rule.CategoryId.Equals("windows", StringComparison.OrdinalIgnoreCase) || _adminRunner is null)
        {
            return Skip("Exec.SkipAdminMessage");
        }

        var freeBefore = FreeBytesOnSystemDrive();
        var adminResult = await _adminRunner
            .RunAsync(BuildWindowsAdminJob(), cancellationToken, subSteps)
            .ConfigureAwait(false);
        var freeAfter = FreeBytesOnSystemDrive();

        // Space reclaimed is counted even when one of the operations failed.
        var freed = freeBefore >= 0 && freeAfter >= 0 && freeAfter > freeBefore
            ? freeAfter - freeBefore
            : 0;

        if (adminResult.Success)
        {
            return Done(freed, "Exec.AdminDoneMessage");
        }

        var failingOperation = adminResult.Operations.FirstOrDefault(result => !result.Success);
        return Fail("Exec.AdminFailedMessage", failingOperation is null ? adminResult.Log : failingOperation.Message)
            with { Freed = freed };
    }

    private async Task<StepOutcome> RunAdminTargetCleanupAsync(ScanRule rule, CleanupAction action, CancellationToken cancellationToken)
    {
        if (!rule.CategoryId.Equals("windows", StringComparison.OrdinalIgnoreCase) || _adminRunner is null)
        {
            return Skip("Exec.SkipAdminMessage");
        }

        var targets = (action.Targets ?? Array.Empty<string>())
            .Where(target => WindowsLeftoverTargets.Contains(target, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (targets.Count == 0)
        {
            return Skip("Exec.SkipProtectedMessage");
        }

        var freeBefore = FreeBytesOnSystemDrive();
        var job = new AdminJob(
            $"win-item-{DateTime.Now:yyyyMMdd-HHmmss}",
            new[] { new AdminOperationRequest(AdminOperation.DeleteWindowsLeftovers, Paths: targets) });
        var adminResult = await _adminRunner.RunAsync(job, cancellationToken).ConfigureAwait(false);
        var freeAfter = FreeBytesOnSystemDrive();
        var freed = freeBefore >= 0 && freeAfter > freeBefore ? freeAfter - freeBefore : 0;

        if (adminResult.Success)
        {
            return Done(freed, "Exec.AdminDoneMessage");
        }

        var failing = adminResult.Operations.FirstOrDefault(result => !result.Success);
        return Fail("Exec.AdminFailedMessage", failing is null ? adminResult.Log : failing.Message) with { Freed = freed };
    }

    private static IReadOnlyList<string> WindowsLeftoverTargets => new[] { SystemPaths.WinReAgent, SystemPaths.SysReset };

    private StepOutcome DeleteContents(ScanRule rule, CleanupAction action, CancellationToken cancellationToken)
    {
        var isTargetAllowed = CleanupPlanner.CreateTargetFilter(rule.CategoryId, _rules);
        var roots = action.Targets is { Count: > 0 }
            ? action.Targets.Where(isTargetAllowed).ToList()
            : _rules.ExpandRoots(rule);

        if (roots.Count == 0)
        {
            return Skip("Exec.SkipMissingMessage");
        }

        var protectedRoot = false;
        var actionFreed = 0L;
        var rootFailures = 0;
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
                    rootFailures++;
                }
            }
        }
        finally
        {
            RelaunchBrowsers(relaunch);
        }

        var outcome = protectedRoot && actionFreed == 0
            ? Skip("Exec.SkipProtectedMessage")
            : Done(actionFreed);

        return outcome with { Freed = actionFreed, ExtraFailures = rootFailures };
    }

    private static bool AnyProcessRunning(IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            try
            {
                var processes = Process.GetProcessesByName(name);
                ProcessTools.DisposeAll(processes);
                if (processes.Length > 0)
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
        // Turning hibernation off disables hibernate and fast startup; the
        // "windows" category warns about it (Warn.Hibernate). Skip it when
        // hibernation is already off.
        var operations = new List<AdminOperationRequest>();
        if (SystemPaths.HibernationEnabled)
        {
            operations.Add(new(AdminOperation.PowerCfgHibernateOff));
        }

        operations.Add(new(AdminOperation.DeleteWindowsLeftovers));
        // DISM and cleanmgr run until they finish; the user can stop the job. cleanmgr
        // runs unattended and the helper stops it only if it stops doing any work.
        // No DISM "analyze" step: it only reports the component store size, frees
        // nothing, and routinely took longer than the cleanup it precedes.
        operations.Add(new(AdminOperation.DiskCleanup, TimeoutMinutes: AdminOperationRequest.NoTimeLimit));
        operations.Add(new(AdminOperation.DismCleanup, ResetBase: true, TimeoutMinutes: AdminOperationRequest.NoTimeLimit));

        return new AdminJob($"win-{DateTime.Now:yyyyMMdd-HHmmss}", operations);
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
        var processes = names.SelectMany(Process.GetProcessesByName).ToList();

        try
        {
            foreach (var process in processes)
            {
                var executable = ProcessTools.TryGetImagePath(process);
                if (!string.IsNullOrWhiteSpace(executable))
                {
                    relaunch.Add(executable);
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

            CloseOrKill(processes);
        }
        finally
        {
            ProcessTools.DisposeAll(processes);
        }

        return relaunch.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Waits up to 3 s in total (not per process) for processes that were asked
    /// to close, then kills the ones still running.
    /// </summary>
    private static void CloseOrKill(IReadOnlyList<Process> processes)
    {
        var deadline = Stopwatch.StartNew();
        foreach (var process in processes)
        {
            try
            {
                var remaining = (int)Math.Max(0, 3000 - deadline.ElapsedMilliseconds);
                if (!process.WaitForExit(remaining))
                {
                    process.Kill();
                }
            }
            catch
            {
                // already gone
            }
        }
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

    private static async Task<CommandResult> RunWin32UninstallAsync(string command, CancellationToken cancellationToken)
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

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new CommandResult(process.ExitCode, string.Empty);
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

    private static void CloseProcessesUnder(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        var all = Process.GetProcesses();
        var matches = new List<Process>();

        try
        {
            foreach (var process in all)
            {
                var executable = ProcessTools.TryGetImagePath(process);
                if (executable is null || !SafetyGuards.IsUnder(executable, root))
                {
                    continue;
                }

                matches.Add(process);
                try
                {
                    process.CloseMainWindow();
                }
                catch
                {
                    // closing is best-effort
                }
            }

            CloseOrKill(matches);
        }
        finally
        {
            ProcessTools.DisposeAll(all);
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
            var (exitCode, stdout, stderr) = await ProcessTools
                .RunCapturedAsync(fileName, arguments, cancellationToken)
                .ConfigureAwait(false);
            return new CommandResult(exitCode, (stdout + stderr).Trim());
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
