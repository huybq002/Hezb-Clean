using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;
using HezbClean.Core.Scanning;
using Xunit;

namespace HezbClean.Tests;

public sealed class SafetyTests : IDisposable
{
    private readonly string _root;

    public SafetyTests()
    {
        _root = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch
        {
            // test cleanup is best-effort
        }
    }

    [Fact]
    public void FastScanner_MeasuresNestedFiles()
    {
        var nested = Path.Combine(_root, "a");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "one.bin"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(_root, "two.bin"), new byte[2048]);

        var measurement = FastScanner.Measure(_root, CancellationToken.None);

        Assert.Equal(3072, measurement.Bytes);
        Assert.Equal(2, measurement.Files);
    }

    [Fact]
    public void FastScanner_And_Deleter_HandlePathsBeyondMaxPath()
    {
        var deep = _root;
        while (deep.Length < 320)
        {
            deep = Path.Combine(deep, new string('d', 40));
        }

        Directory.CreateDirectory(deep);
        var file = Path.Combine(deep, "deep.bin");
        File.WriteAllBytes(file, new byte[512]);
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden);

        var measurement = FastScanner.Measure(_root, CancellationToken.None);
        Assert.Equal(512, measurement.Bytes);
        Assert.Equal(1, measurement.Files);

        var summary = SafeFileDeleter.DeleteContents(_root, Array.Empty<string>(), CancellationToken.None);
        Assert.Equal(1, summary.FilesDeleted);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void SafeFileDeleter_DeletesOnlyTargetContents()
    {
        var target = Path.Combine(_root, "target");
        var nested = Path.Combine(target, "sub");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "cache.bin"), new byte[512]);
        File.WriteAllBytes(Path.Combine(target, "a.bin"), new byte[256]);

        var outside = Path.Combine(_root, "keep.txt");
        File.WriteAllText(outside, "keep");

        var summary = SafeFileDeleter.DeleteContents(target, Array.Empty<string>(), CancellationToken.None);

        Assert.Equal(768, summary.BytesFreed);
        Assert.False(File.Exists(Path.Combine(target, "a.bin")));
        Assert.False(Directory.Exists(nested));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(target));
    }

    [Fact]
    public void SafeFileDeleter_SkipsExcludedFolders()
    {
        var target = Path.Combine(_root, "temp");
        Directory.CreateDirectory(target);
        var keep = Path.Combine(target, "qoder-cli");
        Directory.CreateDirectory(keep);
        File.WriteAllText(Path.Combine(keep, "session.json"), "x");
        File.WriteAllText(Path.Combine(target, "junk.tmp"), "junk");

        SafeFileDeleter.DeleteContents(target, new[] { "qoder-cli" }, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(keep, "session.json")));
        Assert.False(File.Exists(Path.Combine(target, "junk.tmp")));
    }

    [Fact]
    public void SafetyGuards_ProtectCriticalPaths()
    {
        Assert.True(SafetyGuards.IsProtectedPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(SafetyGuards.IsProtectedPath(@"C:\"));
        Assert.False(SafetyGuards.IsProtectedPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "npm-cache")));
    }

    [Fact]
    public void RuleCatalog_ExpandsWildcardProfiles()
    {
        var basePath = Path.Combine(_root, "profiles");
        Directory.CreateDirectory(Path.Combine(basePath, "A", "Cache"));
        Directory.CreateDirectory(Path.Combine(basePath, "B", "Cache"));

        var roots = RuleCatalog.ExpandPattern(Path.Combine(basePath, "*", "Cache")).ToList();

        Assert.Equal(2, roots.Count);
    }

    [Fact]
    public async Task Executor_SkipsPreviewActions()
    {
        var action = new CleanupAction(
            "temp", "temp", "Act.Temp.Title", "Act.Temp.Detail",
            123, SafetyLevel.Safe, false, "delete", Array.Empty<string>(), true);

        var report = await new RealCleanupExecutor(RuleCatalog.Default)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.Single(report.Steps);
        Assert.Equal(StepStatus.Skipped, report.Steps[0].Status);
        Assert.Equal(0, report.FreedBytes);
    }

    [Fact]
    public async Task Executor_SkipsAdminActions()
    {
        var action = new CleanupAction(
            "windows", "windows", "Act.Windows.Title", "Act.Windows.Detail",
            123, SafetyLevel.Caution, true, "admin", Array.Empty<string>(), false);

        var report = await new RealCleanupExecutor(RuleCatalog.Default)
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.Equal(StepStatus.Skipped, report.Steps[0].Status);
        Assert.Equal(0, report.FreedBytes);
    }

    [Fact]
    public async Task Executor_DeletesCuratedRootEndToEnd()
    {
        var target = Path.Combine(_root, "cache");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "a.tmp");
        File.WriteAllBytes(file, new byte[100]);
        var outside = Path.Combine(_root, "keep.txt");
        File.WriteAllText(outside, "keep");

        var rule = new ScanRule(
            "test", "Cat.Temp.Name", "Cat.Temp.Desc", SafetyLevel.Safe, false,
            new[] { target }, Array.Empty<string>(), Array.Empty<string>(),
            "Act.Temp.Title", "Act.Temp.Detail", Array.Empty<string>(), true);

        var action = new CleanupAction(
            "test", "test", "Act.Temp.Title", "Act.Temp.Detail",
            100, SafetyLevel.Safe, false, "delete", Array.Empty<string>(), false);

        var report = await new RealCleanupExecutor(new RuleCatalog(new[] { rule }))
            .ExecuteAsync(new CleanupPlan(new[] { action }), null, CancellationToken.None);

        Assert.Equal(StepStatus.Done, report.Steps[0].Status);
        Assert.Equal(100, report.FreedBytes);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(target));
    }
}
