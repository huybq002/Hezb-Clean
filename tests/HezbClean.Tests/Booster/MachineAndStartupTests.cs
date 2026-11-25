using FluentAssertions;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Processes;
using HezbClean.Booster.Platform.Startup;
using Microsoft.Win32;

namespace HezbClean.Tests.Booster;

public sealed class MachineAndStartupTests : IDisposable
{
    private readonly string _root = @"Software\HezbCleanTests\" + Guid.NewGuid().ToString("N");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, false);

    private static HardwareProfile Hw(double ramGb = 16, bool hdd = false, bool laptop = false, bool battery = false) =>
        new(laptop, battery, ramGb, hdd, true, 22631, false);

    // ---- machine score ----

    [Fact]
    public void Score_OldMachine_IsWeak_WithAdvice()
    {
        var r = MachineScore.Rate(new MachineFacts(Hw(ramGb: 4, hdd: true), 2, false, 20));
        r.Level.Should().Be(MachineLevel.Weak);
        r.Advice.Should().Contain(["RamLow", "Hdd", "DriverOld"]);
    }

    [Fact]
    public void Score_ReferenceLaptop_IsMedium()
    {
        // i5-1135G7 (8 threads), 16 GB, NVMe, Iris Xe
        var r = MachineScore.Rate(new MachineFacts(Hw(laptop: true), 8, false, 2));
        r.Level.Should().Be(MachineLevel.Medium);
        r.Points.Should().Be(4); // RAM 2 + SSD 1 + 8 threads 1 + iGPU 0
    }

    [Fact]
    public void Score_Gaming_IsGood()
    {
        MachineScore.Rate(new MachineFacts(Hw(32), 16, true, 1)).Level.Should().Be(MachineLevel.Good);
    }

    [Fact]
    public void Score_Boundaries()
    {
        MachineScore.Rate(new MachineFacts(Hw(8), 6, false, null)).Points.Should().Be(1 + 1 + 1);
        MachineScore.Rate(new MachineFacts(Hw(8), 6, false, null)).Level.Should().Be(MachineLevel.Medium);
        MachineScore.Rate(new MachineFacts(Hw(8), 4, false, null)).Level.Should().Be(MachineLevel.Weak);
    }

    // ---- presets ----

    [Fact]
    public void Presets_NeverEnableRiskySwitches_ExceptHarmlessGameMode()
    {
        foreach (var preset in Enum.GetValues<Preset>())
        {
            var (toggles, _) = PresetFactory.Build(preset, Hw(laptop: true));
            toggles["boost.autoclose"].Should().BeFalse(preset.ToString());
            toggles["boost.gamedvr"].Should().BeFalse(preset.ToString());
        }
    }

    [Fact]
    public void WeakPreset_TurnsOnMemoryHelp_AndSuggestFollowsLevel()
    {
        var hw = Hw(ramGb: 4, hdd: true);
        var (toggles, _) = PresetFactory.Build(Preset.Weak, hw);
        toggles["boost.standby"].Should().BeTrue();
        toggles["boost.deprioritize"].Should().BeTrue();
        toggles["boost.diskservices"].Should().BeTrue();

        PresetFactory.Suggest(hw, MachineLevel.Weak).Should().Be(Preset.Weak);
        PresetFactory.Suggest(Hw(laptop: true), MachineLevel.Medium).Should().Be(Preset.Laptop);
        PresetFactory.Suggest(Hw(), MachineLevel.Good).Should().Be(Preset.Default);
    }

    // ---- startup manager ----

    private StartupManager NewManager()
    {
        var cu = Registry.CurrentUser;
        var source = new StartupSource("Test", StartupKind.RunKey, cu, RegistryView.Default, _root + @"\Run",
            cu, _root + @"\Approved");
        return new StartupManager(ProcessRules.LoadEmbedded(), [source]);
    }

    private void AddRun(string name, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_root + @"\Run");
        key.SetValue(name, command);
    }

    [Fact]
    public void Startup_ListsEntries_EnabledByDefault()
    {
        AddRun("MyUpdater", @"""C:\Program Files\Vendor\upd.exe"" /silent");
        var entry = NewManager().List().Single();
        entry.Name.Should().Be("MyUpdater");
        entry.Enabled.Should().BeTrue();
        entry.Locked.Should().BeFalse();
    }

    [Fact]
    public void Startup_DisableAndEnable_UseTaskManagerApprovedFormat()
    {
        AddRun("MyUpdater", @"C:\Program Files\Vendor\upd.exe");
        var manager = NewManager();
        var id = manager.List().Single().Id;

        manager.SetEnabled(id, false);
        manager.List().Single().Enabled.Should().BeFalse();
        using (var key = Registry.CurrentUser.OpenSubKey(_root + @"\Approved"))
        {
            var data = (byte[])key!.GetValue("MyUpdater")!;
            data.Length.Should().Be(12);
            (data[0] & 1).Should().Be(1);
        }

        manager.SetEnabled(id, true);
        manager.List().Single().Enabled.Should().BeTrue();

        using var run = Registry.CurrentUser.OpenSubKey(_root + @"\Run");
        run!.GetValue("MyUpdater").Should().NotBeNull("nothing is ever deleted");
    }

    [Theory]
    [InlineData("SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe")]
    [InlineData("UniKey", @"C:\Tools\UniKeyNT.exe")]
    [InlineData("RtkAudUService", @"C:\Windows\System32\RtkAudUService64.exe")]
    public void Startup_ProtectedEntries_AreLocked_AndCannotBeSwitched(string name, string command)
    {
        AddRun(name, command);
        var manager = NewManager();
        var entry = manager.List().Single();
        entry.Locked.Should().BeTrue();

        var act = () => manager.SetEnabled(entry.Id, false);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Startup_ExeOf_ParsesQuotedAndPlainCommands()
    {
        StartupManager.ExeOf(@"""C:\A B\x.exe"" --flag").Should().Be(@"C:\A B\x.exe");
        StartupManager.ExeOf(@"C:\Tools\y.exe -x").Should().Be(@"C:\Tools\y.exe");
    }
}
