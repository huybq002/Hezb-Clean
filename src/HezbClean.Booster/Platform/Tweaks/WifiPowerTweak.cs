using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Power;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>N1: Wi-Fi adapter power saving = Maximum Performance on the active scheme (AC and DC).</summary>
public sealed class WifiPowerTweak(PowerApi power, ILogger<WifiPowerTweak>? log = null) : ITweak
{
    public TweakInfo Info { get; } = new("net.wifipower", TweakCategory.Network, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => hw.HasWifi;

    private static readonly IReadOnlyList<(Guid sub, Guid setting, uint value)> Targets =
        [(PowerGuids.SubWireless, PowerGuids.WirelessPowerSaving, 0u)];

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct) =>
        Task.FromResult(PowerSettingCore.Capture(power, Info.Id, Targets));

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        PowerSettingCore.Apply(power, Targets);
        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct) =>
        Task.FromResult(PowerSettingCore.Restore(power, snapshot, log));
}
