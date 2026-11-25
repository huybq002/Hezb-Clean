using System.Management;
using System.Runtime.InteropServices;

namespace HezbClean.Booster.Hosting;

/// <summary>One reading of machine-wide CPU load and memory. Read-only, no admin needed.</summary>
public readonly record struct MetricsSample(double CpuPercent, double AvailableMb, double TotalMb);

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
