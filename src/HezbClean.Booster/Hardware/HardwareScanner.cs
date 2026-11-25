using System.Management;
using System.Runtime.InteropServices;
using HezbClean.Booster.Core.Hardware;

namespace HezbClean.Booster.Hardware;

public sealed partial class HardwareScanner
{
    public HardwareProfile Scan()
    {
        bool? chassis = Probe(ProbeChassis);
        bool? battery = Probe(ProbeBattery);
        return new HardwareProfile(
            IsLaptop: HardwareMapping.CombineLaptop(chassis, battery),
            OnBattery: IsOnBattery(),
            TotalRamGb: Probe(ProbeRamGb) ?? 0,
            SystemDiskIsHdd: Probe(ProbeSystemDiskIsHdd) ?? false,
            HasWifi: Probe(ProbeHasWifi) ?? false,
            OsBuild: Probe(ProbeOsBuild) ?? 0,
            IsModernStandby: Probe(ProbeModernStandby) ?? false);
    }

    public bool IsOnBattery()
    {
        try
        {
            return GetSystemPowerStatus(out var s) && HardwareMapping.IsOnBattery(s.ACLineStatus);
        }
        catch { return false; }
    }

    private static T? Probe<T>(Func<T?> f) where T : struct
    {
        try { return f(); } catch { return null; }
    }

    // ---- WMI ----
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(5);
    private static System.Management.EnumerationOptions WmiOptions() => new() { Timeout = WmiTimeout };

    private static bool? ProbeChassis()
    {
        using var s = new ManagementObjectSearcher(null, "SELECT ChassisTypes FROM Win32_SystemEnclosure", WmiOptions());
        foreach (ManagementBaseObject o in s.Get())
            if (o["ChassisTypes"] is ushort[] types && HardwareMapping.IsLaptopChassis(types)) return true;
        return false;
    }

    private static bool? ProbeBattery()
    {
        using var s = new ManagementObjectSearcher(null, "SELECT DeviceID FROM Win32_Battery", WmiOptions());
        using var c = s.Get();
        return c.Count > 0;
    }

    private static bool? ProbeSystemDiskIsHdd() =>
        ProbeSystemDisk() is { } d ? HardwareMapping.IsHddMediaType(d.MediaType) : null;

    internal readonly record struct SystemDiskInfo(uint DiskNumber, ushort MediaType);

    /// <summary>True when the drive letter lives on an HDD, false for SSD/NVMe, null when unknown.</summary>
    public static bool? IsHddDrive(char letter)
    {
        try { return ProbeDisk(letter) is { } d ? HardwareMapping.IsHddMediaType(d.MediaType) : null; }
        catch { return null; }
    }

    internal static SystemDiskInfo? ProbeSystemDisk()
    {
        var drive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd(':', (char)92);
        return drive.Length == 0 ? null : ProbeDisk(drive[0]);
    }

    internal static SystemDiskInfo? ProbeDisk(char driveLetter)
    {
        char letter = char.ToUpperInvariant(driveLetter);
        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage", new ConnectionOptions { Timeout = WmiTimeout });
        scope.Connect();
        uint? diskNumber = null;
        using (var ps = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DriveLetter, DiskNumber FROM MSFT_Partition"), WmiOptions()))
            foreach (ManagementBaseObject p in ps.Get())
                if (p["DriveLetter"] is char dl && char.ToUpperInvariant(dl) == letter && p["DiskNumber"] is uint dn) { diskNumber = dn; break; }
        if (diskNumber is null) return null;
        using var ds = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk"), WmiOptions());
        foreach (ManagementBaseObject d in ds.Get())
            if (d["DeviceId"]?.ToString() == diskNumber.Value.ToString() && d["MediaType"] is ushort mt)
                return new SystemDiskInfo(diskNumber.Value, mt);
        return null;
    }

    // ---- Native ----
    private static double? ProbeRamGb()
    {
        var m = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref m)) return null;
        return Math.Round(m.ullTotalPhys / 1024.0 / 1024 / 1024, 1);
    }

    private static unsafe int? ProbeOsBuild()
    {
        // RTL_OSVERSIONINFOW is 276 bytes: size,major,minor,build(offset 12),...
        byte* buf = stackalloc byte[276];
        *(uint*)buf = 276;
        if (RtlGetVersion(buf) != 0) return null;
        return (int)*(uint*)(buf + 12);
    }

    private static unsafe bool? ProbeModernStandby()
    {
        // SYSTEM_POWER_CAPABILITIES is 76 bytes; AoAc BOOLEAN at offset 20.
        byte* buf = stackalloc byte[76];
        if (CallNtPowerInformation(SystemPowerCapabilities, null, 0, buf, 76) != 0) return null;
        return buf[20] != 0;
    }

    private static bool? ProbeHasWifi()
    {
        if (WlanOpenHandle(2, 0, out _, out var h) != 0) return null;
        try
        {
            if (WlanEnumInterfaces(h, 0, out var list) != 0) return null;
            try { return Marshal.ReadInt32(list) >= 1; }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(h, 0); }
    }

    private const int SystemPowerCapabilities = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int RtlGetVersion(byte* info);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial int CallNtPowerInformation(int level, void* input, uint inLen, byte* output, uint outLen);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanOpenHandle(uint clientVersion, nint reserved, out uint negotiated, out nint handle);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanEnumInterfaces(nint handle, nint reserved, out nint list);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanCloseHandle(nint handle, nint reserved);

    [LibraryImport("wlanapi.dll")]
    private static partial void WlanFreeMemory(nint p);
}
