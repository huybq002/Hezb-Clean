using HezbClean.Core;
using HezbClean.Core.Admin;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;
using Xunit;

namespace HezbClean.Tests;

public sealed class AdminTests
{
    [Fact]
    public void Validator_RejectsEmptyJob()
    {
        var error = AdminJobValidator.Validate(new AdminJob("", Array.Empty<AdminOperationRequest>()));
        Assert.NotNull(error);
    }

    [Fact]
    public void Validator_AcceptsValidJob()
    {
        var error = AdminJobValidator.Validate(new AdminJob(
            "job-1",
            new[] { new AdminOperationRequest(AdminOperation.DismAnalyze) }));

        Assert.Null(error);
    }

    [Fact]
    public void Validator_RejectsUnknownOperation()
    {
        var error = AdminJobValidator.Validate(new AdminJob(
            "job-2",
            new[] { new AdminOperationRequest((AdminOperation)99) }));

        Assert.NotNull(error);
    }

    [Fact]
    public async Task Executor_RunsAdminActionThroughRunner()
    {
        var called = false;
        var runner = new FakeAdminRunner(job =>
        {
            called = true;
            return new AdminJobResult(
                job.JobId,
                true,
                job.Operations.Select(request => new AdminOperationResult(request.Operation, true, "ok", string.Empty)).ToList(),
                "ok");
        });

        var action = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        var report = await new RealCleanupExecutor(RuleCatalog.Default, runner)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.True(called);
        Assert.Equal(StepStatus.Done, report.Steps[0].Status);
    }

    private sealed class FakeAdminRunner : IAdminActionRunner
    {
        private readonly Func<AdminJob, AdminJobResult> _handler;

        public FakeAdminRunner(Func<AdminJob, AdminJobResult> handler)
        {
            _handler = handler;
        }

        public Task<AdminJobResult> RunAsync(
            AdminJob job,
            CancellationToken cancellationToken,
            IProgress<AdminOperationProgress>? progress = null)
        {
            var result = _handler(job);
            if (progress is not null)
            {
                for (var index = 0; index < job.Operations.Count; index++)
                {
                    var operation = job.Operations[index].Operation;
                    progress.Report(new AdminOperationProgress(operation, index + 1, job.Operations.Count, false, false, null));
                    progress.Report(new AdminOperationProgress(operation, index + 1, job.Operations.Count, true, true, "ok"));
                }
            }

            return Task.FromResult(result);
        }
    }

    [Fact]
    public void ProgressFile_LinesRoundTrip_AndRejectGarbage()
    {
        var start = AdminProgressFile.ParseLine(AdminProgressFile.StartLine(2, 5, AdminOperation.DismCleanup));
        Assert.Equal(new AdminOperationProgress(AdminOperation.DismCleanup, 2, 5, false, false, null), start);

        var ok = AdminProgressFile.ParseLine(AdminProgressFile.EndLine(2, 5, AdminOperation.DismCleanup, true, "ok"));
        Assert.Equal(new AdminOperationProgress(AdminOperation.DismCleanup, 2, 5, true, true, "ok"), ok);

        // '|' and newlines in a message must not break the line format.
        var fail = AdminProgressFile.ParseLine(
            AdminProgressFile.EndLine(3, 5, AdminOperation.DiskCleanup, false, "timeout|after\r\n5 minutes"));
        Assert.NotNull(fail);
        Assert.False(fail!.Success);
        Assert.Equal("timeout/after  5 minutes", fail.Message);

        Assert.Null(AdminProgressFile.ParseLine("start|0|5|DismCleanup"));
        Assert.Null(AdminProgressFile.ParseLine("start|6|5|DismCleanup"));
        Assert.Null(AdminProgressFile.ParseLine("start|1|5|NotAnOperation"));
        Assert.Null(AdminProgressFile.ParseLine("end|1|5|DismCleanup|maybe|x"));
        Assert.Null(AdminProgressFile.ParseLine("garbage"));
        Assert.Equal(@"C:\jobs\win-1.progress", AdminProgressFile.PathFor(@"C:\jobs\win-1.job.json"));
    }

    [Fact]
    public void ProgressFile_ReadsCompleteLinesOnly_WhileHelperIsWriting()
    {
        var folder = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "job.progress");
            Assert.Empty(AdminProgressFile.ReadCompleteLines(path));

            AdminProgressFile.Append(path, AdminProgressFile.StartLine(1, 2, AdminOperation.PowerCfgHibernateOff));
            File.AppendAllText(path, "end|1|2|PowerCfgHibernateOff|ok|half writ"); // no newline yet

            var lines = AdminProgressFile.ReadCompleteLines(path);
            Assert.Single(lines);
            Assert.StartsWith("start|1|2", lines[0]);

            File.AppendAllText(path, "ten" + Environment.NewLine);
            Assert.Equal(2, AdminProgressFile.ReadCompleteLines(path).Count);

            // A reader holding the file open must not block the helper's appends.
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                AdminProgressFile.Append(path, AdminProgressFile.StartLine(2, 2, AdminOperation.DismCleanup));
            }

            Assert.Equal(3, AdminProgressFile.ReadCompleteLines(path).Count);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Executor_ReportsEachAdminOperation_AndMovesOverallPercentInsideTheStep()
    {
        var runner = new FakeAdminRunner(job => new AdminJobResult(
            job.JobId,
            true,
            job.Operations.Select(request => new AdminOperationResult(request.Operation, true, "ok", string.Empty)).ToList(),
            "ok"));

        var windows = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);
        var preview = new CleanupAction(
            "temp", "temp", "Act.Temp.Title", "Act.Temp.Detail",
            1, SafetyLevel.Safe, false, "delete", Array.Empty<string>(), true);

        var updates = new List<ExecutionProgress>();
        await new RealCleanupExecutor(RuleCatalog.Default, runner)
            .ExecuteAsync(
                new CleanupPlan(new[] { preview, windows }),
                new InlineProgress<ExecutionProgress>(update => { lock (updates) { updates.Add(update); } }),
                CancellationToken.None);

        var sub = updates.Where(update => update.SubStep is not null).ToList();
        // 4 operations (no DISM analysis; hibernation-off is skipped when it is already off) x (start, end)
        var operationCount = HezbClean.Core.SystemPaths.HibernationEnabled ? 4 : 3;
        Assert.Equal(operationCount * 2, sub.Count);
        Assert.All(sub, update => Assert.Equal("windows", update.CurrentActionId));
        Assert.All(sub, update => Assert.Equal(StepStatus.Running, update.Status));
        Assert.False(sub[0].SubStep!.Finished);
        Assert.True(sub[1].SubStep!.Finished);

        // The windows step is the 2nd of 2: its share is 50..100%. Percent must advance inside it, never go back.
        Assert.All(sub, update => Assert.InRange(update.Percent, 50d, 100d));
        Assert.Equal(sub.Select(update => update.Percent).OrderBy(percent => percent), sub.Select(update => update.Percent));
        Assert.True(sub[^1].Percent >= 99.9);
        Assert.True(sub[0].Percent < sub[^1].Percent);
    }

    [Fact]
    public async Task Executor_WindowsJob_RunsDismAndCleanmgrUntilTheyFinish()
    {
        AdminJob? captured = null;
        var runner = new FakeAdminRunner(job =>
        {
            captured = job;
            return new AdminJobResult(job.JobId, true, Array.Empty<AdminOperationResult>(), "ok");
        });

        var action = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        await new RealCleanupExecutor(RuleCatalog.Default, runner)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.NotNull(captured);
        // DISM "analyze" only reports a size and frees nothing: it is not part of the job.
        Assert.DoesNotContain(captured!.Operations, request => request.Operation == AdminOperation.DismAnalyze);

        foreach (var operation in new[] { AdminOperation.DiskCleanup, AdminOperation.DismCleanup })
        {
            // No fixed time limit: a timer must never kill a cleanup halfway (cleanmgr has an
            // activity watchdog in the helper instead).
            Assert.Equal(
                AdminOperationRequest.NoTimeLimit,
                captured!.Operations.Single(request => request.Operation == operation).TimeoutMinutes);
        }

        Assert.True(captured!.Operations.Single(request => request.Operation == AdminOperation.DismCleanup).ResetBase);
    }

    private static System.Diagnostics.Process StartLongProcess(int seconds)
        => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", $"-n {seconds} 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;

    [Fact]
    public async Task WaitForExitOrSignal_StopsWhenTheCancelFileAppears_WithoutAnyTimeLimit()
    {
        var folder = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var cancelFile = Path.Combine(folder, "job.cancel");
        using var process = StartLongProcess(30);
        try
        {
            var signal = Task.Run(async () =>
            {
                await Task.Delay(1200);
                File.WriteAllText(cancelFile, string.Empty);
            });

            var started = System.Diagnostics.Stopwatch.StartNew();
            var outcome = ProcessTools.WaitForExitOrSignal(process, cancelFile, limit: null, pollInterval: TimeSpan.FromMilliseconds(100));
            await signal;

            Assert.Equal(ProcessTools.WaitOutcome.Cancelled, outcome);
            Assert.InRange(started.ElapsedMilliseconds, 1000, 4000); // reacted to the file, did not wait the full 30 s
            Assert.False(process.HasExited); // the caller decides how to stop it

            ProcessTools.TryKill(process);
            Assert.True(process.WaitForExit(5000));
        }
        finally
        {
            ProcessTools.TryKill(process);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void WaitForExitOrSignal_NoLimitMeansTheProcessIsNeverTimedOut()
    {
        using var process = StartLongProcess(3);
        var started = System.Diagnostics.Stopwatch.StartNew();

        // A process that takes longer than a 1 s "limit" would have been killed; without one it finishes.
        var outcome = ProcessTools.WaitForExitOrSignal(process, cancelFile: null, limit: null, pollInterval: TimeSpan.FromMilliseconds(100));

        Assert.Equal(ProcessTools.WaitOutcome.Exited, outcome);
        Assert.True(started.ElapsedMilliseconds >= 1500);
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void WaitForExitOrSignal_ReportsATimeoutOnlyWhenALimitWasGiven()
    {
        using var process = StartLongProcess(30);
        try
        {
            var outcome = ProcessTools.WaitForExitOrSignal(
                process, cancelFile: null, limit: TimeSpan.FromMilliseconds(600), pollInterval: TimeSpan.FromMilliseconds(100));
            Assert.Equal(ProcessTools.WaitOutcome.TimedOut, outcome);
        }
        finally
        {
            ProcessTools.TryKill(process);
        }
    }

    [Fact]
    public async Task ReadAllReportingPercent_FollowsDismProgressDrawnWithCarriageReturns()
    {
        // DISM redraws one line with \r; nothing is available line by line until it ends.
        var dismOutput =
            "Deployment Image Servicing and Management tool\r\nVersion: 10.0.26100.1\r\n\r\n" +
            "[                           0.0%                           ]\r" +
            "[=====                     10.0%                           ]\r" +
            "[=====                     10.4%                           ]\r" + // under one whole step: not reported
            "[==============            50.0%                           ]\r" +
            "[===========================65.0%=====                     ]\r" +
            "[==========================100.0%==========================]\r\n" +
            "The operation completed successfully.\r\n";

        var seen = new List<double>();
        var text = await ProcessTools.ReadAllReportingPercentAsync(new StringReader(dismOutput), seen.Add);

        Assert.Equal(dismOutput, text); // the full output is still captured for the log
        Assert.Equal(new[] { 0d, 10d, 50d, 65d, 100d }, seen);
    }

    [Fact]
    public async Task ReadAllReportingPercent_IgnoresNumbersThatAreNotPercentages()
    {
        var seen = new List<double>();
        await ProcessTools.ReadAllReportingPercentAsync(
            new StringReader("Version: 10.0.26100.1\r\nImage size: 6.2 GB\r\n250% is not a percentage\r\n"), seen.Add);
        Assert.Empty(seen);
    }

    [Fact]
    public void ProgressFile_PercentLines_RoundTripAndStayInRange()
    {
        var line = AdminProgressFile.PercentLine(3, 4, AdminOperation.DismCleanup, 65.04);
        Assert.Equal("pct|3|4|DismCleanup|65", line);
        var parsed = AdminProgressFile.ParseLine(line);
        Assert.Equal(new AdminOperationProgress(AdminOperation.DismCleanup, 3, 4, false, false, null, 65d), parsed);

        Assert.Null(AdminProgressFile.ParseLine("pct|3|4|DismCleanup|101"));
        Assert.Null(AdminProgressFile.ParseLine("pct|3|4|DismCleanup|abc"));
        Assert.Null(AdminProgressFile.ParseLine("pct|3|4|DismCleanup"));
    }

    [Fact]
    public async Task Executor_OverallPercentFollowsTheOperationPercentage()
    {
        var windows = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        var runner = new PercentRunner();
        var updates = new List<ExecutionProgress>();
        await new RealCleanupExecutor(RuleCatalog.Default, runner)
            .ExecuteAsync(
                new CleanupPlan(new[] { windows }),
                new InlineProgress<ExecutionProgress>(update => { lock (updates) { updates.Add(update); } }),
                CancellationToken.None);

        // The DISM cleanup is the last operation: it owns the final 1/total of this single step.
        var total = HezbClean.Core.SystemPaths.HibernationEnabled ? 4d : 3d;
        var start = (total - 1) / total * 100d;
        var share = 100d / total;
        var dism = updates.Where(update => update.SubStep is { Percent: not null }).ToList();
        var expected = new[] { start + 0.25 * share, start + 0.5 * share, start + 0.9 * share };
        Assert.Equal(expected.Length, dism.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index], dism[index].Percent, 6);
        }
    }

    private sealed class PercentRunner : IAdminActionRunner
    {
        public Task<AdminJobResult> RunAsync(
            AdminJob job,
            CancellationToken cancellationToken,
            IProgress<AdminOperationProgress>? progress = null)
        {
            var total = job.Operations.Count;
            foreach (var percent in new[] { 25d, 50d, 90d })
            {
                progress?.Report(new AdminOperationProgress(AdminOperation.DismCleanup, total, total, false, false, null, percent));
            }

            return Task.FromResult(new AdminJobResult(job.JobId, true, Array.Empty<AdminOperationResult>(), "ok"));
        }
    }

    [Fact]
    public async Task Executor_StoppedRun_ReturnsReportOfWhatRan()
    {
        using var cts = new CancellationTokenSource();
        var runner = new FakeAdminRunner(job =>
        {
            cts.Cancel(); // the user stops the run while the first step is working
            return new AdminJobResult(job.JobId, true, Array.Empty<AdminOperationResult>(), "ok");
        });

        CleanupAction Windows(string id) => new(
            id, "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        var report = await new RealCleanupExecutor(RuleCatalog.Default, runner)
            .ExecuteAsync(new CleanupPlan(new[] { Windows("windows"), Windows("windows-2") }), null, cts.Token);

        Assert.True(report.Cancelled);
        Assert.Equal(2, report.Steps.Count);
        Assert.Equal(StepStatus.Skipped, report.Steps[1].Status);
        Assert.Equal("Exec.Cancelled", report.Steps[1].MessageKey);
    }

    [Fact]
    public async Task Executor_IgnoresLatePercentOfAnOperationThatEnded()
    {
        var windows = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        var runner = new LatePercentRunner();
        var updates = new List<ExecutionProgress>();
        await new RealCleanupExecutor(RuleCatalog.Default, runner).ExecuteAsync(
            new CleanupPlan(new[] { windows }),
            new InlineProgress<ExecutionProgress>(update => { lock (updates) { updates.Add(update); } }),
            CancellationToken.None);

        var withPercent = updates.Where(update => update.SubStep is { Percent: not null }).ToList();
        Assert.Single(withPercent);
        Assert.Equal(50d, withPercent[0].SubStep!.Percent);
    }

    private sealed class LatePercentRunner : IAdminActionRunner
    {
        public Task<AdminJobResult> RunAsync(
            AdminJob job,
            CancellationToken cancellationToken,
            IProgress<AdminOperationProgress>? progress = null)
        {
            var total = job.Operations.Count;
            progress?.Report(new AdminOperationProgress(AdminOperation.DiskCleanup, 3, total, false, false, null, 50));
            progress?.Report(new AdminOperationProgress(AdminOperation.DiskCleanup, 3, total, true, true, null));
            // read after the operation ended: must not pull the progress back
            progress?.Report(new AdminOperationProgress(AdminOperation.DiskCleanup, 3, total, false, false, null, 60));
            return Task.FromResult(new AdminJobResult(job.JobId, true, Array.Empty<AdminOperationResult>(), "ok"));
        }
    }

    [Fact]
    public async Task ReadAllReportingPercent_ReportsASecondBarAfterTheFirstEnds()
    {
        var seen = new List<double>();
        await ProcessTools.ReadAllReportingPercentAsync(
            new StringReader("[ 0.0% ]\r[ 50.0% ]\r[ 100.0% ]\r\n[ 0.0% ]\r[ 40.0% ]\r[ 100.0% ]\r\n"), seen.Add);
        Assert.Equal(new[] { 0d, 50d, 100d, 0d, 40d, 100d }, seen);
    }

    [Fact]
    public void WaitForExitOrSignal_StopsWaitingWhenThereIsNoActivity()
    {
        using var process = StartLongProcess(30);
        try
        {
            var outcome = ProcessTools.WaitForExitOrSignal(
                process, null, null, TimeSpan.FromMilliseconds(100), activity: () => 42, idleLimit: TimeSpan.FromMilliseconds(600));
            Assert.Equal(ProcessTools.WaitOutcome.Stalled, outcome);
        }
        finally
        {
            ProcessTools.TryKill(process);
        }
    }

    [Fact]
    public void WaitForExitOrSignal_KeepsWaitingWhileThereIsActivity()
    {
        using var process = StartLongProcess(3); // about 2 seconds
        long counter = 0;
        var outcome = ProcessTools.WaitForExitOrSignal(
            process, null, null, TimeSpan.FromMilliseconds(100), activity: () => ++counter, idleLimit: TimeSpan.FromMilliseconds(300));
        Assert.Equal(ProcessTools.WaitOutcome.Exited, outcome);
    }

    [Fact]
    public void SampleActivity_GrowsWhileAProcessWorks()
    {
        var first = ProcessTools.SampleActivity(Environment.ProcessId);
        var spin = System.Diagnostics.Stopwatch.StartNew();
        var sink = 0d;
        while (spin.ElapsedMilliseconds < 300)
        {
            sink += Math.Sqrt(spin.ElapsedTicks);
        }

        Assert.True(sink > 0);
        Assert.True(ProcessTools.SampleActivity(Environment.ProcessId) > first);
    }

    [Fact]
    public void DiskCleanupPreset_LeavesUserDataHandlersOut()
    {
        foreach (var name in new[] { "DownloadsFolder", "Recycle Bin", "Previous Installations",
                     "Windows ESD installation files", "User file versions" })
        {
            Assert.DoesNotContain(name, HezbClean.Core.Cleanup.DiskCleanupPreset.SafeHandlers);
        }

        Assert.Contains("Temporary Files", HezbClean.Core.Cleanup.DiskCleanupPreset.SafeHandlers);
        Assert.Equal("/sagerun:742", HezbClean.Core.Cleanup.DiskCleanupPreset.Arguments);
        Assert.EndsWith("0742", HezbClean.Core.Cleanup.DiskCleanupPreset.ValueName);
    }

    [Fact]
    public void CancelFile_LivesNextToTheJob()
    {
        Assert.Equal(@"C:\jobs\win-1.cancel", AdminProgressFile.CancelPathFor(@"C:\jobs\win-1.job.json"));
        Assert.NotEqual(AdminProgressFile.PathFor(@"C:\jobs\win-1.job.json"), AdminProgressFile.CancelPathFor(@"C:\jobs\win-1.job.json"));
    }

    [Fact]
    public async Task Executor_RunsStoreUninstallWithoutCatalogRule()
    {
        // The "apps" category has no catalog rule; the uninstall-store branch must still
        // execute (and succeed for an unknown package) instead of hitting the rule-null failure.
        var action = new CleanupAction(
            "apps", "apps", "App Name", "Act.UninstallStore.Detail",
            42, SafetyLevel.Caution, false, "uninstall-store",
            new[] { "Warn.Uninstall" }, false,
            new[] { "HezbClean.Tests.MissingPackage_123" },
            "HezbClean.Tests.MissingPackage_123");

        var report = await new RealCleanupExecutor(RuleCatalog.Default)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.Equal(StepStatus.Done, report.Steps[0].Status);
    }
}
