using System.Diagnostics;
using FluentAssertions;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Processes;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Network;
using HezbClean.Booster.Platform.Processes;
using HezbClean.Booster.Platform.Tweaks;
using Microsoft.Win32;

namespace HezbClean.Tests.Booster;

public sealed class NetworkAndProcessTweakTests : IDisposable
{
    private readonly string _root = @"Software\HezbCleanTests\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _hive = Registry.CurrentUser;

    private static readonly TweakContext Ctx = new(
        new HardwareProfile(true, false, 16, false, true, 22631, false), new Settings(), [], null);

    public void Dispose() => _hive.DeleteSubKeyTree(_root, false);

    private DeliveryOptimizationTweak NewDo() => new(_hive, _root + @"\Policies\DO");

    [Fact]
    public async Task DeliveryOpt_Apply_Sets10Percent_RestoreRemovesWhenPreviouslyMissing()
    {
        var tweak = NewDo();
        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);

        using (var key = _hive.OpenSubKey(_root + @"\Policies\DO"))
        {
            key!.GetValue("DOPercentageMaxBackgroundBandwidth").Should().Be(10);
            key.GetValue("DOPercentageMaxForegroundBandwidth").Should().Be(10);
        }

        (await tweak.RestoreAsync(snap, default)).Should().Be(RestoreResult.Restored);
        _hive.OpenSubKey(_root + @"\Policies\DO").Should().BeNull("the key did not exist before, so it is removed");
    }

    [Fact]
    public async Task DeliveryOpt_Restore_PutsBackPreviousValue()
    {
        using (var pre = _hive.CreateSubKey(_root + @"\Policies\DO"))
            pre.SetValue("DOPercentageMaxBackgroundBandwidth", 50, RegistryValueKind.DWord);

        var tweak = NewDo();
        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);
        await tweak.RestoreAsync(snap, default);

        using var key = _hive.OpenSubKey(_root + @"\Policies\DO");
        key!.GetValue("DOPercentageMaxBackgroundBandwidth").Should().Be(50);
        key.GetValue("DOPercentageMaxForegroundBandwidth").Should().BeNull();
    }

    [Fact]
    public async Task DeliveryOpt_Restore_KeepsValueTheUserChanged()
    {
        var tweak = NewDo();
        var snap = await tweak.CaptureAsync(Ctx, default);
        await tweak.ApplyAsync(Ctx, default);
        using (var key = _hive.OpenSubKey(_root + @"\Policies\DO", true))
            key!.SetValue("DOPercentageMaxBackgroundBandwidth", 33, RegistryValueKind.DWord);

        (await tweak.RestoreAsync(snap, default)).Should().Be(RestoreResult.SkippedUserChanged);
        using var after = _hive.OpenSubKey(_root + @"\Policies\DO");
        after!.GetValue("DOPercentageMaxBackgroundBandwidth").Should().Be(33);
    }

    [Fact]
    public async Task PingMonitor_Loopback_ProducesSamples()
    {
        using var monitor = new PingMonitor(TimeProvider.System);
        monitor.Start("127.0.0.1");
        await Task.Delay(3500);
        monitor.Target.Samples.Should().BeGreaterThanOrEqualTo(2);
        monitor.Target.LossPercent.Should().Be(0);
        monitor.Stop();
        monitor.IsRunning.Should().BeFalse();
    }

    [Fact]
    public void Snapshot_NeverReturnsSkippedPids()
    {
        var self = Environment.ProcessId;
        var rows = new ProcessSnapshotProvider().Snapshot(new HashSet<int> { self });
        rows.Should().NotContain(p => p.Pid == self);
        rows.Should().NotBeEmpty();
    }

    [Fact]
    public void WithDescendants_IncludesChildProcess()
    {
        using var child = Process.Start(new ProcessStartInfo("ping", "-n 4 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        try
        {
            Thread.Sleep(300);
            new ProcessSnapshotProvider().WithDescendants([Environment.ProcessId]).Should().Contain(child.Id);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    [Fact]
    public void Snapshot_ProtectsCurrentProcess_AsUnknownOrOther_NeverAutoClose()
    {
        var provider = new ProcessSnapshotProvider();
        var classifier = new ProcessClassifier(ProcessRules.LoadEmbedded());
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var ctx = new ClassifyContext(new HashSet<int>(), new HashSet<int>(), new HashSet<string>(), sid, [], []);

        var me = provider.Snapshot(new HashSet<int>()).Single(p => p.Pid == Environment.ProcessId);
        classifier.Classify(me, ctx).Should().NotBe(ProcessCategory.AutoClose);
    }
}
