namespace HezbClean.Booster.Core.Hardware;

public sealed record HardwareProfile(bool IsLaptop, bool OnBattery, double TotalRamGb,
    bool SystemDiskIsHdd, bool HasWifi, int OsBuild, bool IsModernStandby)
{
    public bool IsWindows11 => OsBuild >= 22000;
}
