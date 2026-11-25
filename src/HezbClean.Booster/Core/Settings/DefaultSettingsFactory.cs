using HezbClean.Booster.Core.Hardware;

namespace HezbClean.Booster.Core.Configuration;

public static class DefaultSettingsFactory
{
    public static Settings Create(HardwareProfile hw)
    {
        var s = new Settings
        {
            ThermalMode = hw.IsLaptop ? ThermalMode.Balanced : ThermalMode.Performance,
        };
        foreach (var id in new[] { "boost.power", "boost.priority", "boost.deprioritize", "boost.autoclose",
                     "boost.gamedvr", "cool.mode", "net.wifipower", "net.deliveryopt" })
            s.TweakEnabled[id] = true;
        s.TweakEnabled["boost.standby"] = hw.TotalRamGb <= 8;
        s.TweakEnabled["net.wifiscan"] = hw.HasWifi;
        return s;
    }
}
