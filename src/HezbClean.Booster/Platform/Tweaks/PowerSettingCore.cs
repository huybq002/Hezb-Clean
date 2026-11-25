using System.Text.Json;
using System.Text.Json.Serialization;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Power;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>One power setting: values before Apply and the values Apply writes, for AC and DC.</summary>
internal sealed record PowerSettingEntry(Guid Sub, Guid Setting, uint OldAc, uint OldDc, uint NewAc, uint NewDc);

internal sealed record PowerSettingPayload(Guid Scheme, List<PowerSettingEntry> Entries);

[JsonSerializable(typeof(PowerSettingPayload))]
internal sealed partial class PowerSettingJsonContext : JsonSerializerContext;

public enum SettingRestore { Write, Unchanged, UserChanged }

/// <summary>Shared logic of tweaks that write fixed values into the active power scheme (AC and DC).</summary>
internal static class PowerSettingCore
{
    /// <summary>Compare-based decision for one value: only touch it if it still holds what Apply wrote.</summary>
    internal static SettingRestore Decide(uint current, uint applied, uint old)
    {
        if (current == applied) return old == applied ? SettingRestore.Unchanged : SettingRestore.Write;
        return current == old ? SettingRestore.Unchanged : SettingRestore.UserChanged;
    }

    /// <summary>
    /// Aggregation rule: any API failure => Failed; else any value the user changed => SkippedUserChanged
    /// (the other values are still restored); else Restored (everything restored or already original).
    /// </summary>
    internal static RestoreResult Aggregate(IEnumerable<RestoreResult> parts)
    {
        var failed = false; var skipped = false;
        foreach (var r in parts)
        {
            if (r == RestoreResult.Failed) failed = true;
            else if (r == RestoreResult.SkippedUserChanged) skipped = true;
        }
        return failed ? RestoreResult.Failed : skipped ? RestoreResult.SkippedUserChanged : RestoreResult.Restored;
    }

    public static TweakSnapshot Capture(PowerApi power, string id, IReadOnlyList<(Guid sub, Guid setting, uint value)> targets)
    {
        var scheme = power.GetActiveScheme();
        var entries = targets.Select(t => new PowerSettingEntry(t.sub, t.setting,
            power.ReadAc(scheme, t.sub, t.setting), power.ReadDc(scheme, t.sub, t.setting), t.value, t.value)).ToList();
        return new TweakSnapshot(id,
            JsonSerializer.Serialize(new PowerSettingPayload(scheme, entries), PowerSettingJsonContext.Default.PowerSettingPayload),
            null);
    }

    /// <summary>Writes to the scheme that is active now (B1 may have switched it); each write re-activates it.</summary>
    public static void Apply(PowerApi power, IReadOnlyList<(Guid sub, Guid setting, uint value)> targets)
    {
        var scheme = power.GetActiveScheme();
        foreach (var (sub, setting, value) in targets)
        {
            power.WriteAc(scheme, sub, setting, value);
            power.WriteDc(scheme, sub, setting, value);
        }
    }

    public static RestoreResult Restore(PowerApi power, TweakSnapshot snapshot, ILogger? log)
    {
        try
        {
            var p = JsonSerializer.Deserialize(snapshot.PayloadJson, PowerSettingJsonContext.Default.PowerSettingPayload)!;
            var parts = new List<RestoreResult>();
            foreach (var e in p.Entries)
            {
                parts.Add(RestoreOne(e.OldAc, e.NewAc, () => power.ReadAc(p.Scheme, e.Sub, e.Setting),
                    v => power.WriteAc(p.Scheme, e.Sub, e.Setting, v), log));
                parts.Add(RestoreOne(e.OldDc, e.NewDc, () => power.ReadDc(p.Scheme, e.Sub, e.Setting),
                    v => power.WriteDc(p.Scheme, e.Sub, e.Setting, v), log));
            }
            return Aggregate(parts);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Power setting restore failed");
            return RestoreResult.Failed;
        }
    }

    private static RestoreResult RestoreOne(uint old, uint applied, Func<uint> read, Action<uint> write, ILogger? log)
    {
        try
        {
            switch (Decide(read(), applied, old))
            {
                case SettingRestore.Write: write(old); return RestoreResult.Restored;
                case SettingRestore.Unchanged: return RestoreResult.Restored;
                default: return RestoreResult.SkippedUserChanged;
            }
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Power setting restore step failed");
            return RestoreResult.Failed;
        }
    }
}
