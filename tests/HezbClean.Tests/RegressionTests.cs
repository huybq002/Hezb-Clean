using System.Diagnostics;
using System.IO;
using HezbClean.Core;
using HezbClean.Core.Admin;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;
using Xunit;

namespace HezbClean.Tests;

public sealed class RegressionTests
{
    private sealed class CapturingRunner : IAdminActionRunner
    {
        public List<AdminJob> Jobs { get; } = new();

        public Task<AdminJobResult> RunAsync(AdminJob job, CancellationToken cancellationToken, IProgress<AdminOperationProgress>? progress = null)
        {
            Jobs.Add(job);
            return Task.FromResult(new AdminJobResult(
                job.JobId,
                true,
                job.Operations.Select(o => new AdminOperationResult(o.Operation, true, "ok", string.Empty)).ToList(),
                "ok"));
        }
    }

    private sealed class SyncProgress : IProgress<ExecutionProgress>
    {
        private readonly Action<ExecutionProgress> _handler;
        public SyncProgress(Action<ExecutionProgress> handler) => _handler = handler;
        public void Report(ExecutionProgress value) => _handler(value);
    }

    private static string TempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "hezb-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task Executor_PerTargetWindowsItem_OnlyDeletesThatTarget()
    {
        var runner = new CapturingRunner();
        var action = new CleanupAction(
            "item-1", "windows", "t", "d", 10, SafetyLevel.Caution, false, "delete",
            Array.Empty<string>(), false, new[] { SystemPaths.SysReset });

        var report = await new RealCleanupExecutor(RuleCatalog.Default, runner)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.Equal(StepStatus.Done, report.Steps[0].Status);
        var request = Assert.Single(Assert.Single(runner.Jobs).Operations);
        Assert.Equal(AdminOperation.DeleteWindowsLeftovers, request.Operation);
        Assert.Equal(new[] { SystemPaths.SysReset }, request.Paths);
    }

    [Fact]
    public async Task Executor_Cancel_ReturnsPartialReport()
    {
        using var cts = new CancellationTokenSource();
        CleanupAction Preview(string id) => new(
            id, "windows", "t", "d", 10, SafetyLevel.Caution, false, "delete",
            Array.Empty<string>(), true);

        // Cancel as soon as the first step reports Done.
        var progress = new SyncProgress(p =>
        {
            if (p.Status == StepStatus.Skipped)
            {
                cts.Cancel();
            }
        });

        var report = await new RealCleanupExecutor(RuleCatalog.Default)
            .ExecuteAsync(new CleanupPlan(new[] { Preview("a"), Preview("b"), Preview("c") }), progress, cts.Token);

        Assert.Equal(StepStatus.Skipped, report.Steps[0].Status);
        Assert.All(report.Steps, step => Assert.Equal(StepStatus.Skipped, step.Status));
        Assert.Equal("Exec.Cancelled", report.Steps[2].MessageKey);
        Assert.Equal(3, report.ActionsSkipped);
    }

    [Fact]
    public void Validator_NullOperationsOrElements_ReturnError()
    {
        Assert.NotNull(AdminJobValidator.Validate(new AdminJob("j1", null!)));
        Assert.NotNull(AdminJobValidator.Validate(new AdminJob("j1", new AdminOperationRequest[] { null! })));
    }

    [Fact]
    public void Validator_LeftoverPaths_OnlyKnownFolders()
    {
        Assert.Null(AdminJobValidator.Validate(new AdminJob("j2", new[]
        {
            new AdminOperationRequest(AdminOperation.DeleteWindowsLeftovers, Paths: new[] { SystemPaths.SysReset })
        })));
        Assert.NotNull(AdminJobValidator.Validate(new AdminJob("j3", new[]
        {
            new AdminOperationRequest(AdminOperation.DeleteWindowsLeftovers, Paths: new[] { @"C:\Users" })
        })));
    }

    [Fact]
    public void ValidateFilePath_RejectsJunctionAncestor()
    {
        var root = TempDir();
        try
        {
            var real = Path.Combine(root, "real");
            Directory.CreateDirectory(real);
            File.WriteAllText(Path.Combine(real, "x.exe"), "x");
            var link = Path.Combine(root, "link");
            Junction(link, real);

            Assert.Null(AdminJobValidator.ValidateFilePath(Path.Combine(real, "x.exe")));
            Assert.NotNull(AdminJobValidator.ValidateFilePath(Path.Combine(link, "x.exe")));
        }
        finally
        {
            Directory.Delete(Path.Combine(root, "link"));
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ValidateFilePath_RejectsCriticalSubtreesAndShortNames()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.NotNull(AdminJobValidator.ValidateFilePath(Path.Combine(windows, "System32", "x.dll")));
        Assert.NotNull(AdminJobValidator.ValidateFilePath(Path.Combine(programFiles, "App", "x.exe")));
        Assert.NotNull(AdminJobValidator.ValidateFilePath(Path.Combine(user, ".ssh", "id_rsa")));
        Assert.NotNull(AdminJobValidator.ValidateFilePath(Path.Combine(Path.GetPathRoot(windows)!, "PROGRA~1", "App", "x.exe")));
    }

    [Fact]
    public async Task Relocate_CrossVolumeCopy_Succeeds_AndLeavesJunction()
    {
        var root = TempDir();
        try
        {
            var source = Path.Combine(root, "src");
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            File.WriteAllText(Path.Combine(source, "sub", "a.txt"), "hello");
            var destination = Path.Combine(root, "dest");

            var result = await SafeRelocator.RelocateAcrossVolumesAsync(source, destination, 5);

            Assert.True(result.Success, result.Error);
            Assert.True((new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0);
            Assert.Equal("hello", File.ReadAllText(Path.Combine(source, "sub", "a.txt")));
            Assert.True(File.Exists(Path.Combine(destination, "sub", "a.txt")));
            Assert.False(Directory.Exists(source + ".hezb-old"));
        }
        finally
        {
            if (Directory.Exists(Path.Combine(root, "src")))
            {
                Directory.Delete(Path.Combine(root, "src")); // junction only, keeps dest data
            }

            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Relocate_CrossVolumeCopy_Failure_KeepsSourceIntact()
    {
        var root = TempDir();
        try
        {
            var source = Path.Combine(root, "src");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "a.txt"), "hello");
            var destination = Path.Combine(root, "dest");

            // Claim more bytes than exist so the copy verification fails.
            var result = await SafeRelocator.RelocateAcrossVolumesAsync(source, destination, 1_000_000);

            Assert.False(result.Success);
            Assert.True(File.Exists(Path.Combine(source, "a.txt")));
            Assert.False((new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0);
            Assert.False(Directory.Exists(destination));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
