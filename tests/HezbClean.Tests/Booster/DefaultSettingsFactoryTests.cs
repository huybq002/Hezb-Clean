using FluentAssertions;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;

namespace HezbClean.Tests.Booster;

public class DefaultSettingsFactoryTests
{
    [Fact]
    public void Defaults_Laptop8GbHdd_EnablesStandbyAndBalancedThermal()
    {
        var s = DefaultSettingsFactory.Create(new HardwareProfile(true, false, 8, true, true, 22631, true));
        s.TweakEnabled["boost.standby"].Should().BeTrue();
        s.ThermalMode.Should().Be(ThermalMode.Balanced);
        s.TweakEnabled["net.wifiscan"].Should().BeTrue();
    }

    [Fact]
    public void Defaults_Desktop16GbNoWifi_StandbyOffPerformanceWifiScanOff()
    {
        var s = DefaultSettingsFactory.Create(new HardwareProfile(false, false, 16, false, false, 22631, false));
        s.TweakEnabled["boost.standby"].Should().BeFalse();
        s.ThermalMode.Should().Be(ThermalMode.Performance);
        s.TweakEnabled["net.wifiscan"].Should().BeFalse();
    }

    [Theory]
    [InlineData("boost.power")]
    [InlineData("boost.priority")]
    [InlineData("boost.deprioritize")]
    [InlineData("boost.autoclose")]
    [InlineData("boost.gamedvr")]
    [InlineData("cool.mode")]
    [InlineData("net.wifipower")]
    [InlineData("net.deliveryopt")]
    public void Defaults_AlwaysOnTweaks_AreTrue(string id)
    {
        var s = DefaultSettingsFactory.Create(new HardwareProfile(false, false, 16, false, false, 22631, false));
        s.TweakEnabled[id].Should().BeTrue();
    }

    [Fact]
    public void Defaults_Laptop16Gb_StandbyOffBalanced()
    {
        var s = DefaultSettingsFactory.Create(new HardwareProfile(true, false, 16, false, true, 22631, false));
        s.TweakEnabled["boost.standby"].Should().BeFalse();
        s.ThermalMode.Should().Be(ThermalMode.Balanced);
    }
}
