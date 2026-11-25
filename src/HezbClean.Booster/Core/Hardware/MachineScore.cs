namespace HezbClean.Booster.Core.Hardware;

public enum MachineLevel { Weak, Medium, Good }

/// <summary>Facts the score needs beyond <see cref="HardwareProfile"/>.</summary>
public sealed record MachineFacts(HardwareProfile Hardware, int LogicalCores, bool HasDiscreteGpu, int? GpuDriverAgeMonths);

/// <summary>Result: a level plus advice keys the UI turns into sentences (key "Advice.{Key}").</summary>
public sealed record MachineRating(MachineLevel Level, int Points, IReadOnlyList<string> Advice);

/// <summary>
/// Spec section 10: rate the PC as Weak / Medium / Good. Points: RAM 0-2, system drive 0-1, CPU threads 0-2,
/// graphics 0-1 (max 6). Weak is 0-2, Medium 3-4, Good 5-6. Pure and deterministic, so it is unit-tested.
/// </summary>
public static class MachineScore
{
    public static MachineRating Rate(MachineFacts f)
    {
        var hw = f.Hardware;
        var points = 0;
        points += hw.TotalRamGb >= 15 ? 2 : hw.TotalRamGb >= 7.5 ? 1 : 0;
        points += hw.SystemDiskIsHdd ? 0 : 1;
        points += f.LogicalCores >= 12 ? 2 : f.LogicalCores >= 6 ? 1 : 0;
        points += f.HasDiscreteGpu ? 1 : 0;

        var advice = new List<string>();
        if (hw.TotalRamGb < 7.5) advice.Add("RamLow");
        else if (hw.TotalRamGb < 15 && !f.HasDiscreteGpu) advice.Add("RamForIgpu");
        if (hw.SystemDiskIsHdd) advice.Add("Hdd");
        if (f.GpuDriverAgeMonths is > 12) advice.Add("DriverOld");
        if (hw.IsLaptop && hw.OnBattery) advice.Add("OnBattery");

        var level = points <= 2 ? MachineLevel.Weak : points <= 4 ? MachineLevel.Medium : MachineLevel.Good;
        return new MachineRating(level, points, advice);
    }
}
