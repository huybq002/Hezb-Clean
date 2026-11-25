using System.Management;
using System.Runtime.InteropServices;

namespace HezbClean.Booster.Hosting;

/// <summary>One reading of machine-wide CPU load and memory. Read-only, no admin needed.</summary>
public readonly record struct MetricsSample(double CpuPercent, double AvailableMb, double TotalMb);

/// <summary>Signal is 0..100 (WLAN signal quality); rate is the current transmit rate in Mbps.</summary>
public sealed record WifiInfo(string Ssid, int SignalPercent, double TxMbps);

public sealed record GpuInfo(string Name, DateTime? DriverDate)
{
    /// <summary>Whole months since the driver was released, or null when unknown.</summary>
    public int? DriverAgeMonths => DriverDate is { } d
        ? Math.Max(0, (DateTime.Now.Year - d.Year) * 12 + DateTime.Now.Month - d.Month)
        : null;
}

public sealed partial class SystemMetrics
{
    private ulong _idle, _kernel, _user;
    private bool _hasPrevious;

    /// <summary>CPU % is the load since the previous call (first call reads 0).</summary>
    public MetricsSample Sample()
    {
        var cpu = 0.0;
        if (ReadTimes(out var idle, out var kernel, out var user))
        {
            if (_hasPrevious)
            {
                var dIdle = idle - _idle;
                var dTotal = (kernel - _kernel) + (user - _user); // kernel time includes idle
                if (dTotal > 0) cpu = Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
            }

            (_idle, _kernel, _user, _hasPrevious) = (idle, kernel, user, true);
        }

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref mem)
            ? new MetricsSample(cpu, mem.AvailPhys / 1048576.0, mem.TotalPhys / 1048576.0)
            : new MetricsSample(cpu, 0, 0);
    }

    /// <summary>Primary video controller (the one with the largest adapter RAM). Null if WMI fails.</summary>
    public static GpuInfo? ReadGpu()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(null,
                new ObjectQuery("SELECT Name, DriverDate, AdapterRAM FROM Win32_VideoController"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5) });
            GpuInfo? best = null;
            long bestRam = -1;
            foreach (ManagementBaseObject o in searcher.Get())
            {
                var name = o["Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                DateTime? date = null;
                if (o["DriverDate"] is string raw && raw.Length >= 8)
                    try { date = ManagementDateTimeConverter.ToDateTime(raw); } catch { }
                var ram = o["AdapterRAM"] is uint r ? r : 0;
                if (ram > bestRam) { bestRam = ram; best = new GpuInfo(name!, date); }
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Current Wi-Fi connection of the first connected adapter, or null (wired / not connected / no WLAN service).</summary>
    public static unsafe WifiInfo? ReadWifi()
    {
        if (WlanOpenHandle(2, 0, out _, out var handle) != 0) return null;
        try
        {
            if (WlanEnumInterfaces(handle, 0, out var list) != 0 || list == 0) return null;
            try
            {
                // WLAN_INTERFACE_INFO_LIST: count, index, items of 532 bytes (GUID, WCHAR[256], state at +528).
                var count = *(int*)list;
                for (var i = 0; i < count; i++)
                {
                    var item = (byte*)list + 8 + i * 532;
                    if (*(int*)(item + 528) != 1) continue; // 1 = connected
                    var itf = *(Guid*)item;
                    if (WlanQueryInterface(handle, in itf, 7, 0, out var size, out var data, out _) != 0 || data == 0) continue;
                    try
                    {
                        // WLAN_CONNECTION_ATTRIBUTES: state, mode, profile WCHAR[256], then the association block.
                        if (size < 588) continue;
                        var assoc = (byte*)data + 520;
                        var ssidLen = Math.Min(*(int*)assoc, 32);
                        var ssid = System.Text.Encoding.UTF8.GetString(assoc + 4, ssidLen);
                        var signal = (int)*(uint*)(assoc + 56);
                        var txKbps = *(uint*)(assoc + 64);
                        return new WifiInfo(ssid, Math.Clamp(signal, 0, 100), txKbps / 1000.0);
                    }
                    finally { WlanFreeMemory(data); }
                }

                return null;
            }
            finally { WlanFreeMemory(list); }
        }
        catch
        {
            return null;
        }
        finally { WlanCloseHandle(handle, 0); }
    }

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanOpenHandle(uint clientVersion, nint reserved, out uint negotiated, out nint handle);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanCloseHandle(nint handle, nint reserved);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanEnumInterfaces(nint handle, nint reserved, out nint list);

    [LibraryImport("wlanapi.dll")]
    private static partial void WlanFreeMemory(nint memory);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanQueryInterface(nint handle, in Guid itf, uint opcode, nint reserved,
        out uint dataSize, out nint data, out int valueType);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
        public static implicit operator ulong(FileTime t) => ((ulong)t.High << 32) | t.Low;
    }

    private static bool ReadTimes(out ulong idle, out ulong kernel, out ulong user)
    {
        var ok = GetSystemTimes(out var i, out var k, out var u);
        (idle, kernel, user) = (i, k, u);
        return ok;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetSystemTimes")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
