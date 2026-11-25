using FluentAssertions;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Tweaks;
using Microsoft.Win32;

namespace HezbClean.Tests.Booster;

public sealed class DiskAndGameModeTweakTests : IDisposable
{
    private readonly string _root = @"Software\HezbCleanTests\" + Guid.NewGuid().ToString("N");

    private static readonly TweakContext Ctx = new(
        new HardwareProfile(true, false, 8, true, true, 22631, false), new Settings(), [], null);

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, false);

    private sealed class FakeServices : IServiceControl
    {
        public HashSet<string> Running { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Calls { get; } = [];

        public bool IsRunning(string name) => Running.Contains(name);

        public void Stop(string name)
        {
            Calls.Add("stop " + name);
            Running.Remove(name);
        }

        public void Start(string name)
        {
            Calls.Add("start " + name);
            Running.Add(name);
        }
    }

    [Fact]
    public void DiskServices_OnlyApplicableOnHdd()
    {
        var tweak = new DiskServicesTweak(new FakeServices());
        tweak.IsApplicable(Ctx.Hardware).Should().BeTrue();
        tweak.IsApplicable(Ctx.Hardware with { SystemDiskIsHdd = false }).Should().BeFalse();
    }

    [Fact]
    public async Task DiskServices_StopsRunning_RestoresOnlyThoseThatWereRunning()
    {
        var fake = new FakeServices();
        fake.Running.Add("SysMain"); // WSearch was already stopped by the user
        var tweak = new DiskServicesTweak(fake);

        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);
        fake.Running.Should().BeEmpty();

        (await tweak.RestoreAsync(snap, default)).Should().Be(RestoreResult.Restored);
        fake.Running.Should().BeEquivalentTo(["SysMain"]);
        fake.Calls.Should().NotContain("start WSearch");
    }

    [Fact]
    public async Task DiskServices_Restore_LeavesServiceAlreadyRunningAgain()
    {
        var fake = new FakeServices();
        fake.Running.Add("SysMain");
        var tweak = new DiskServicesTweak(fake);
        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);
        fake.Running.Add("SysMain"); // Windows or the user started it again

        await tweak.RestoreAsync(snap, default);
        fake.Calls.Count(c => c == "start SysMain").Should().Be(0);
    }

    private GameModeTweak NewGameMode() => new(Registry.CurrentUser, _root + @"\GameBar");

    [Fact]
    public async Task GameMode_Apply_SetsOne_RestoreDeletesWhenMissingBefore()
    {
        var tweak = NewGameMode();
        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);

        using (var key = Registry.CurrentUser.OpenSubKey(_root + @"\GameBar"))
            key!.GetValue("AutoGameModeEnabled").Should().Be(1);

        (await tweak.RestoreAsync(snap, default)).Should().Be(RestoreResult.Restored);
        using var after = Registry.CurrentUser.OpenSubKey(_root + @"\GameBar");
        after!.GetValue("AutoGameModeEnabled").Should().BeNull();
    }

    [Fact]
    public async Task GameMode_Restore_PutsBackZero_AndKeepsUserChange()
    {
        using (var pre = Registry.CurrentUser.CreateSubKey(_root + @"\GameBar"))
            pre.SetValue("AutoGameModeEnabled", 0, RegistryValueKind.DWord);

        var tweak = NewGameMode();
        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);
        await tweak.RestoreAsync(snap, default);
        using (var key = Registry.CurrentUser.OpenSubKey(_root + @"\GameBar"))
            key!.GetValue("AutoGameModeEnabled").Should().Be(0);

        await tweak.ApplyAsync(Ctx, default);
        using (var key = Registry.CurrentUser.OpenSubKey(_root + @"\GameBar", true))
            key!.SetValue("AutoGameModeEnabled", 5, RegistryValueKind.DWord);
        (await tweak.RestoreAsync(snap, default)).Should().Be(RestoreResult.SkippedUserChanged);
    }
}
