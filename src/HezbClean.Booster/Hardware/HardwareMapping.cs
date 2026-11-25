namespace HezbClean.Booster.Hardware;

/// <summary>Pure OS-independent mapping rules, split out for unit testing.</summary>
public static class HardwareMapping
{
    private static readonly HashSet<ushort> LaptopChassisTypes = [8, 9, 10, 14, 31, 32];

    public static bool IsLaptopChassis(IEnumerable<ushort> chassisTypes) =>
        chassisTypes.Any(LaptopChassisTypes.Contains);

    /// <summary>Laptop if chassis says so or a battery exists. Null = probe failed.</summary>
    public static bool CombineLaptop(bool? chassis, bool? hasBattery) =>
        chassis == true || hasBattery == true;

    /// <summary>MSFT_PhysicalDisk.MediaType: 3 = HDD, 4 = SSD, 5 = SCM.</summary>
    public static bool IsHddMediaType(ushort mediaType) => mediaType == 3;

    /// <summary>ACLineStatus: 0 offline, 1 online, 255 unknown.</summary>
    public static bool IsOnBattery(byte acLineStatus) => acLineStatus == 0;
}
