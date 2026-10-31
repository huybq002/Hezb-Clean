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
}
