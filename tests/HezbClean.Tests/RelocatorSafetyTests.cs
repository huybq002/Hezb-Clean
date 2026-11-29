using System.Diagnostics;
using System.IO;
using HezbClean.Core.Cleanup;
using Xunit;

namespace HezbClean.Tests;

/// <summary>End-to-end checks that a moved folder keeps working through its junction.</summary>
public sealed class RelocatorSafetyTests
{
    // Not %TEMP%: some sandboxes virtualize it, which breaks writes through junctions.
    private static string TempDir(string? baseDir = null)
    {
        baseDir ??= Path.Combine(AppContext.BaseDirectory, "reloc-work");
        var path = Path.Combine(baseDir, "reloc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static bool IsJunction(string path)
        => (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0;

    private static void Cleanup(string root, params string[] links)
    {
        foreach (var link in links)
        {
            if (Directory.Exists(link) && IsJunction(link))
            {
                Directory.Delete(link, false); // junction only, keeps the target data
            }
        }

        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>A writable folder on a different fixed NTFS drive than the test work folder, or null.</summary>
    private static string? OtherDriveBase()
    {
        var current = Path.GetPathRoot(AppContext.BaseDirectory);
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var drive = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady &&
                        d.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase) &&
                        !d.Name.Equals(current, StringComparison.OrdinalIgnoreCase) &&
                        d.AvailableFreeSpace > 1L << 30)
            .Select(d => d.Name)
            .FirstOrDefault();
        if (drive is null)
        {
            return null;
        }

        return drive.Equals(systemRoot, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HezbCleanTests")
            : Path.Combine(drive, ".hezb-test");
    }

    private static string MakeApp(string root)
    {
        var app = Path.Combine(root, "MyApp");
        Directory.CreateDirectory(Path.Combine(app, "data", "nested"));
        File.WriteAllText(Path.Combine(app, "config.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(app, "data", "nested", "db.bin"), new string('x', 5000));
        Directory.CreateDirectory(Path.Combine(app, "empty"));
        File.SetAttributes(Path.Combine(app, "config.json"), FileAttributes.Hidden);
        return app;
    }

    private static void AssertAppWorksThroughOldPath(string app)
    {
        Assert.True(IsJunction(app));
        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(app, "config.json")));
        Assert.Equal(5000, File.ReadAllText(Path.Combine(app, "data", "nested", "db.bin")).Length);
        Assert.True(Directory.Exists(Path.Combine(app, "empty")));

        // Programs must still be able to create, rewrite and delete files via the old path.
        var created = Path.Combine(app, "data", "new.txt");
        File.WriteAllText(created, "written after move");
        File.AppendAllText(created, "!");
        Assert.Equal("written after move!", File.ReadAllText(created));
        File.Delete(created);
        Directory.CreateDirectory(Path.Combine(app, "newdir"));
        Directory.Delete(Path.Combine(app, "newdir"));
    }

    [Fact]
    public async Task SameVolumeMove_AppStillWorksThroughOldPath()
    {
        var root = TempDir();
        var dest = Path.Combine(root, "dest");
        var app = MakeApp(root);
        try
        {
            var result = await SafeRelocator.MoveAndJunctionAsync(app, dest, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            AssertAppWorksThroughOldPath(app);
            Assert.Single(Directory.GetDirectories(dest));
        }
        finally
        {
            Cleanup(root, app);
        }
    }

    [Fact]
    public async Task CrossVolumeMove_PreservesFilesAttributesAndWorks()
    {
        var otherBase = OtherDriveBase();
        if (otherBase is null)
        {
            return; // needs a second fixed NTFS drive; nothing to verify on this machine
        }

        var root = TempDir();
        var destRoot = TempDir(otherBase);
        var app = MakeApp(root);
        try
        {
            var result = await SafeRelocator.MoveAndJunctionAsync(app, destRoot, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            AssertAppWorksThroughOldPath(app);
            Assert.False(Directory.Exists(app + ".hezb-old"));

            var moved = Directory.GetDirectories(destRoot).Single();
            Assert.True(File.GetAttributes(Path.Combine(moved, "config.json")).HasFlag(FileAttributes.Hidden));
            Assert.True(Directory.Exists(Path.Combine(moved, "empty")));
        }
        finally
        {
            Cleanup(root, app);
            Cleanup(destRoot);
        }
    }

    [Fact]
    public async Task FolderWithJunctionInside_IsRefusedAndUntouched()
    {
        var root = TempDir();
        var app = MakeApp(root);
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        var inner = Path.Combine(app, "link");
        try
        {
            var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{inner}\" \"{outside}\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
            mk.WaitForExit();

            var result = await SafeRelocator.MoveAndJunctionAsync(app, Path.Combine(root, "dest"), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("junction or symbolic link", result.Error);
            Assert.False(IsJunction(app));
            Assert.True(File.Exists(Path.Combine(app, "config.json")));
        }
        finally
        {
            Cleanup(root, inner);
        }
    }

    [Fact]
    public async Task RunningProgramInsideFolder_IsRefusedAndUntouched()
    {
        var root = TempDir();
        var app = MakeApp(root);
        var exe = Path.Combine(app, "hezbtest.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), exe);
        Process? running = null;
        try
        {
            running = Process.Start(new ProcessStartInfo(exe, "/c ping -n 30 127.0.0.1 >nul")
            { CreateNoWindow = true, UseShellExecute = false })!;
            await Task.Delay(500);

            var result = await SafeRelocator.MoveAndJunctionAsync(app, Path.Combine(root, "dest"), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("close these programs", result.Error);
            Assert.False(IsJunction(app));
            Assert.True(File.Exists(Path.Combine(app, "config.json")));
        }
        finally
        {
            running?.Kill(true);
            running?.WaitForExit();
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SystemAndProgramFolders_AreRefused()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var dest = Path.Combine(Path.GetTempPath(), "never-created-" + Guid.NewGuid().ToString("N"));

        foreach (var source in new[] { Path.Combine(windows, "System32"), windows, programFiles })
        {
            var result = await SafeRelocator.MoveAndJunctionAsync(source, dest, CancellationToken.None);
            Assert.False(result.Success, source);
        }

        Assert.False(Directory.Exists(dest));
    }

    [Fact]
    public async Task DestinationInsideSource_IsRefused()
    {
        var root = TempDir();
        var app = MakeApp(root);
        try
        {
            var result = await SafeRelocator.MoveAndJunctionAsync(app, Path.Combine(app, "dest"), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Contains("inside the folder", result.Error);
            Assert.False(IsJunction(app));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task MoveTwice_SecondAttemptIsRefusedBecauseSourceIsAlreadyAJunction()
    {
        var root = TempDir();
        var app = MakeApp(root);
        try
        {
            var first = await SafeRelocator.MoveAndJunctionAsync(app, Path.Combine(root, "dest"), CancellationToken.None);
            Assert.True(first.Success, first.Error);

            var second = await SafeRelocator.MoveAndJunctionAsync(app, Path.Combine(root, "dest2"), CancellationToken.None);
            Assert.False(second.Success);
            AssertAppWorksThroughOldPath(app);
        }
        finally
        {
            Cleanup(root, app);
        }
    }
}
