using System.Diagnostics;

namespace HezbClean.Booster.Platform.Power;

public sealed class OemToolDetector
{
    private static readonly string[] Exact =
        ["DellPowerManager", "Dell.TechHub", "LenovoVantageService", "MSI.CentralServer"];
    private static readonly string[] Prefix = ["SupportAssist", "ArmouryCrate"];

    private readonly Func<IEnumerable<string>> _processNames;

    public OemToolDetector() : this(RunningProcessNames) { }
    internal OemToolDetector(Func<IEnumerable<string>> processNames) => _processNames = processNames;

    private static IEnumerable<string> RunningProcessNames()
    {
        foreach (var p in Process.GetProcesses())
        {
            string name;
            try { name = p.ProcessName; } catch { continue; } finally { p.Dispose(); }
            yield return name;
        }
    }

    /// <summary>Name of a running vendor thermal/power tool, or null.</summary>
    public string? Detect()
    {
        foreach (var n in _processNames())
        {
            if (Exact.Any(e => n.Equals(e, StringComparison.OrdinalIgnoreCase)) ||
                Prefix.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                return n;
        }
        return null;
    }
}
