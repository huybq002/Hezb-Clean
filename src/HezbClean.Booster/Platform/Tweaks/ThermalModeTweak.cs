using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Power;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>C1: CPU boost mode and max processor state on the active scheme (AC and DC) per ThermalMode.</summary>
public sealed class ThermalModeTweak(PowerApi power, ILogger<ThermalModeTweak>? log = null) : ITweak
{
    public TweakInfo Info { get; } = new("cool.mode", TweakCategory.Cooling, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => true;

    /// <summary>PerfBoostMode: 2 Aggressive, 4 Efficient Aggressive, 0 Disabled. ProcThrottleMax is always 100.</summary>
    internal static (uint boost, uint max) Map(ThermalMode m) => m switch
    {
        ThermalMode.Performance => (2u, 100u),
        ThermalMode.Balanced => (4u, 100u),
        ThermalMode.Cool => (0u, 100u),
        _ => throw new ArgumentOutOfRangeException(nameof(m)),
    };

    private static IReadOnlyList<(Guid sub, Guid setting, uint value)> Targets(TweakContext ctx)
    {
        var (boost, max) = Map(ctx.Settings.ThermalMode);
        return [(PowerGuids.SubProcessor, PowerGuids.PerfBoostMode, boost),
                (PowerGuids.SubProcessor, PowerGuids.ProcThrottleMax, max)];
    }

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct) =>
        Task.FromResult(PowerSettingCore.Capture(power, Info.Id, Targets(ctx)));

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        PowerSettingCore.Apply(power, Targets(ctx));
        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct) =>
        Task.FromResult(PowerSettingCore.Restore(power, snapshot, log));
}
