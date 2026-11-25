using HezbClean.Booster.Core.Hardware;

namespace HezbClean.Booster.Core.Configuration;

public enum Preset { Default, Laptop, Weak }

/// <summary>
/// Ready-made setups (spec section 9). Every preset starts from the Hezb Clean defaults and only flips toggles
/// that help that kind of machine. Risky switches (closing apps, persistent registry changes) are never turned
/// on by a preset except Game Mode, which is harmless and reversible.
/// </summary>
public static class PresetFactory
{
    /// <summary>Hezb Clean defaults: spec defaults, minus the opt-in switches.</summary>
    public static Settings CleanDefaults(HardwareProfile hw)
    {
        var s = DefaultSettingsFactory.Create(hw);
        s.TweakEnabled["boost.gamedvr"] = false;      // persistent registry change: opt-in
        s.TweakEnabled["boost.autoclose"] = false;    // can end a call: opt-in
        s.TweakEnabled["boost.gamemode"] = false;
        s.TweakEnabled["boost.diskservices"] = hw.SystemDiskIsHdd;
        return s;
    }

    /// <summary>Preset suggested for this machine.</summary>
    public static Preset Suggest(HardwareProfile hw, MachineLevel level) =>
        level == MachineLevel.Weak ? Preset.Weak : hw.IsLaptop ? Preset.Laptop : Preset.Default;

    /// <summary>Toggle values and thermal mode a preset sets (does not touch the game list).</summary>
    public static (Dictionary<string, bool> Toggles, ThermalMode Thermal) Build(Preset preset, HardwareProfile hw)
    {
        var s = CleanDefaults(hw);
        switch (preset)
        {
            case Preset.Laptop:
                s.ThermalMode = ThermalMode.Balanced;
                s.TweakEnabled["net.wifiscan"] = hw.HasWifi;
                s.TweakEnabled["net.wifipower"] = hw.HasWifi;
                break;
            case Preset.Weak:
                s.ThermalMode = hw.IsLaptop ? ThermalMode.Balanced : ThermalMode.Performance;
                s.TweakEnabled["boost.standby"] = true;
                s.TweakEnabled["boost.deprioritize"] = true;
                s.TweakEnabled["boost.gamemode"] = true;
                break;
        }

        return (new Dictionary<string, bool>(s.TweakEnabled), s.ThermalMode);
    }
}
