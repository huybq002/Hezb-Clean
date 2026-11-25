using System.Text.Json;
using System.Text.Json.Serialization;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Power;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

internal enum PowerMode { Classic, Overlay, None }

internal sealed record PowerPayload(string Mode, Guid PreviousSchemeGuid, Guid? AppliedSchemeGuid,
    Guid? PreviousOverlayGuid, Guid? AppliedOverlayGuid, Guid? DuplicatedSchemeGuid);

[JsonSerializable(typeof(PowerPayload))]
internal sealed partial class PowerJsonContext : JsonSerializerContext;

/// <summary>B1: High Performance scheme (classic) or Best Performance overlay (Modern Standby).</summary>
public sealed class PowerModeTweak(PowerApi power, OemToolDetector oem, ILogger<PowerModeTweak>? log = null) : ITweak
{
    public const string HpName = "Hezb Booster High Performance";
    public const string OemWarnKey = "Warn.OemTool";

    public TweakInfo Info { get; } = new("boost.power", TweakCategory.Boost, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => true;

    /// <summary>Running vendor tool that may fight the power mode (shown as warning Warn.OemTool), or null.</summary>
    public string? OemWarning => oem.Detect();

    internal static PowerMode Decide(HardwareProfile hw, bool overlaySupported, bool hpSchemeAvailable)
    {
        if (!hw.IsModernStandby) return PowerMode.Classic;
        if (overlaySupported) return PowerMode.Overlay;
        return hpSchemeAvailable ? PowerMode.Classic : PowerMode.None;
    }

    // Windows hides inactive cloned schemes from PowerEnumerate, so the clone lives at a fixed GUID of ours and
    // is found by direct read (not enumeration). Reusable across restarts; orphans cannot accumulate.
    private Guid? FindHp()
    {
        if (power.SchemeExists(PowerGuids.HezbHighPerformance)) return PowerGuids.HezbHighPerformance;
        return power.ListSchemes().Contains(PowerGuids.HighPerformance) ? PowerGuids.HighPerformance : null;
    }

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        var prevScheme = power.GetActiveScheme();
        var overlayOk = power.TryGetOverlay(out var prevOverlay);
        var hp = FindHp();
        var mode = Decide(ctx.Hardware, overlayOk, hp is not null);
        Guid? applied = null, dup = null, appliedOverlay = null;
        if (mode == PowerMode.Classic)
        {
            if (hp is null)
            {
                hp = PowerGuids.HezbHighPerformance;
                power.DuplicateSchemeTo(PowerGuids.HighPerformance, hp.Value);
                try { power.WriteFriendlyName(hp.Value, HpName); }
                catch
                {
                    try { power.DeleteScheme(hp.Value); } catch { /* nothing more to do */ }
                    throw;
                }
                dup = hp;
            }
            applied = hp;
        }
        else if (mode == PowerMode.Overlay) appliedOverlay = PowerGuids.OverlayBestPerformance;

        var p = new PowerPayload(mode.ToString(), prevScheme, applied, overlayOk ? prevOverlay : null,
            appliedOverlay, dup);
        return Task.FromResult(new TweakSnapshot(Info.Id,
            JsonSerializer.Serialize(p, PowerJsonContext.Default.PowerPayload), null));
    }

    public async Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        // Recompute the plan (reuses the scheme Capture cloned, so no duplicate is created).
        var snap = await CaptureAsync(ctx, ct);
        var p = JsonSerializer.Deserialize(snap.PayloadJson, PowerJsonContext.Default.PowerPayload)!;
        switch (Enum.Parse<PowerMode>(p.Mode))
        {
            case PowerMode.Classic:
                power.SetActiveScheme(p.AppliedSchemeGuid!.Value);
                break;
            case PowerMode.Overlay:
                if (!power.TrySetOverlay(p.AppliedOverlayGuid!.Value))
                    log?.LogWarning("Best performance overlay could not be set; power mode unchanged");
                break;
            default:
                log?.LogWarning("No power mode path available (no overlay API, no High Performance scheme)");
                break;
        }
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var p = JsonSerializer.Deserialize(snapshot.PayloadJson, PowerJsonContext.Default.PowerPayload)!;
            switch (Enum.Parse<PowerMode>(p.Mode))
            {
                case PowerMode.Classic:
                    if (power.GetActiveScheme() != p.AppliedSchemeGuid)
                    {
                        DeleteClone(p); // user left our scheme; the (now inactive) clone is only clutter
                        return Done(RestoreResult.SkippedUserChanged);
                    }
                    power.SetActiveScheme(p.PreviousSchemeGuid);
                    DeleteClone(p);
                    return Done(RestoreResult.Restored);
                case PowerMode.Overlay:
                    if (!power.TryGetOverlay(out var cur)) return Done(RestoreResult.Failed);
                    if (cur != p.AppliedOverlayGuid) return Done(RestoreResult.SkippedUserChanged);
                    return Done(power.TrySetOverlay(p.PreviousOverlayGuid ?? PowerGuids.OverlayBalanced)
                        ? RestoreResult.Restored : RestoreResult.Failed);
                default:
                    return Done(RestoreResult.Restored);
            }
        }
        catch (Exception e)
        {
            log?.LogWarning(e, "Power mode restore failed");
            return Done(RestoreResult.Failed);
        }
    }

    private void DeleteClone(PowerPayload p)
    {
        if (p.DuplicatedSchemeGuid is not { } d) return;
        try
        {
            if (power.GetActiveScheme() == d) return;
            power.DeleteScheme(d);
        }
        catch (Exception e) { log?.LogWarning(e, "Could not delete cloned High Performance scheme"); }
    }

    private static Task<RestoreResult> Done(RestoreResult r) => Task.FromResult(r);
}
