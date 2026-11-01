using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;
using Xunit;

namespace HezbClean.Tests;

public sealed class PlannerTests : IDisposable
{
    private readonly string _root;

    public PlannerTests()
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

    private static ScanCategory DriveFolder(string id, string path, long bytes)
        => new(
            id,
            "Folder",
            "Cat.DriveFolder.Desc",
            bytes,
            1,
            SafetyLevel.Caution,
            false,
            path,
            new[] { new ScanItem("Folder", path, bytes) });

    [Fact]
    public void CreateMoveAction_AllowsDriveFolderWithoutCatalogRule()
    {
        var folder = Path.Combine(_root, "Data");
        Directory.CreateDirectory(folder);

        var category = DriveFolder("drive:Data", folder, 1234);

        var action = CleanupPlanner.CreateMoveAction(
            category, folder, 1234, isPreview: false,
            @"H:\HezbClean\moved", RuleCatalog.Default);

        Assert.NotNull(action);
        Assert.Equal("move", action!.Kind);
        Assert.Equal(@"H:\HezbClean\moved", action.Command);
        Assert.Equal(folder, action.Targets![0]);
        Assert.Equal("drive:Data", action.CategoryId);
        Assert.Equal(1234, action.EstimatedBytes);
    }

    [Fact]
    public void CreateMoveAction_RejectsProtectedPath()
    {
        var category = DriveFolder("drive:Data", @"C:\Windows", 10);

        var action = CleanupPlanner.CreateMoveAction(
            category, @"C:\Windows", 10, isPreview: false,
            @"H:\HezbClean\moved", RuleCatalog.Default);

        Assert.Null(action);
    }

    [Fact]
    public void CreateTargetAction_ReturnsNullForDriveFolder()
    {
        var folder = Path.Combine(_root, "Data");
        Directory.CreateDirectory(folder);

        var category = DriveFolder("drive:Data", folder, 42);

        // Must not throw (no catalog rule for "drive:Data") and must not allow delete.
        var action = CleanupPlanner.CreateTargetAction(
            category, folder, 42, isPreview: false, RuleCatalog.Default);

        Assert.Null(action);
    }

    [Fact]
    public void IsTargetAllowed_AcceptsNonProtectedDriveFolder()
    {
        var folder = Path.Combine(_root, "Data");

        Assert.True(CleanupPlanner.IsTargetAllowed("drive:Data", folder, RuleCatalog.Default));
        Assert.False(CleanupPlanner.IsTargetAllowed("drive:Data", @"C:\Windows", RuleCatalog.Default));
    }

    [Fact]
    public void CreateActions_MovesDriveFolderWhenDestinationProvided()
    {
        var folder = Path.Combine(_root, "Media");
        Directory.CreateDirectory(folder);
        var category = DriveFolder("drive:Media", folder, 999);

        var withDestination = CleanupPlanner.CreateActions(
            new[] { category }, isPreview: false, RuleCatalog.Default, @"H:\HezbClean\moved");

        var action = Assert.Single(withDestination);
        Assert.Equal("move", action.Kind);
        Assert.Equal(@"H:\HezbClean\moved", action.Command);
    }

    [Fact]
    public void CreateActions_SkipsDriveFolderWithoutDestination()
    {
        var folder = Path.Combine(_root, "Media");
        Directory.CreateDirectory(folder);
        var category = DriveFolder("drive:Media", folder, 999);

        var actions = CleanupPlanner.CreateActions(
            new[] { category }, isPreview: false, RuleCatalog.Default, null);

        Assert.Empty(actions);
    }

    [Fact]
    public async Task Executor_MovesDriveFolderAction()
    {
        var source = Path.Combine(_root, "Source");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        File.WriteAllBytes(Path.Combine(source, "a.bin"), new byte[64]);

        var destination = Path.Combine(_root, "moved");
        var category = DriveFolder("drive:Source", source, 64);

        var action = CleanupPlanner.CreateMoveAction(
            category, source, 64, isPreview: false, destination, RuleCatalog.Default);

        Assert.NotNull(action);

        var report = await new RealCleanupExecutor(RuleCatalog.Default)
            .ExecuteAsync(new CleanupPlan(new[] { action! }), null, CancellationToken.None);

        Assert.Equal(StepStatus.Done, report.Steps[0].Status);
        Assert.Equal(64, report.FreedBytes);
        Assert.True(Directory.Exists(source), "junction should remain at the old location");
        Assert.True(Directory.EnumerateFiles(destination, "a.bin", SearchOption.AllDirectories).Any(),
            "moved file should live under the destination root");
    }
}
