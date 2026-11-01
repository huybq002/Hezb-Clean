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

        public Task<AdminJobResult> RunAsync(AdminJob job, CancellationToken cancellationToken)
            => Task.FromResult(_handler(job));
    }

    [Fact]
    public async Task Executor_AppliesConfiguredAdminTimeouts()
    {
        AdminJob? captured = null;
        var runner = new FakeAdminRunner(job =>
        {
            captured = job;
            return new AdminJobResult(
                job.JobId,
                true,
                job.Operations.Select(request => new AdminOperationResult(request.Operation, true, "ok", string.Empty)).ToList(),
                "ok");
        });

        var settings = new AppSettings
        {
            AdminDiskCleanupTimeoutMinutes = 33,
            AdminDismAnalyzeTimeoutMinutes = 12,
            AdminDismCleanupTimeoutMinutes = 99
        };

        var action = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        await new RealCleanupExecutor(RuleCatalog.Default, runner, settings)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.NotNull(captured);
        var diskCleanup = captured!.Operations.First(o => o.Operation == AdminOperation.DiskCleanup);
        var dismAnalyze = captured.Operations.First(o => o.Operation == AdminOperation.DismAnalyze);
        var dismCleanup = captured.Operations.First(o => o.Operation == AdminOperation.DismCleanup);
        Assert.Equal(33, diskCleanup.TimeoutMinutes);
        Assert.Equal(12, dismAnalyze.TimeoutMinutes);
        Assert.Equal(99, dismCleanup.TimeoutMinutes);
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
