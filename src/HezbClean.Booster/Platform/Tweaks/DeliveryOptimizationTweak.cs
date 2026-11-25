using System.Text.Json;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace HezbClean.Booster.Platform.Tweaks;

internal sealed record DoPayload(int? OldBackground, int? OldForeground);

/// <summary>
/// N3a: caps Windows Update Delivery Optimization bandwidth (percentage values, so it does not depend on the
/// link speed) while gaming. Needs administrator rights (HKLM policy key). Never touches the DoSvc service.
/// </summary>
public sealed class DeliveryOptimizationTweak : ITweak
{
    public const string DefaultPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
    private const string Background = "DOPercentageMaxBackgroundBandwidth";
    private const string Foreground = "DOPercentageMaxForegroundBandwidth";
    private const int LimitPercent = 10;

    private readonly RegistryKey _root;
    private readonly string _path;
    private readonly ILogger<DeliveryOptimizationTweak>? _log;

    public DeliveryOptimizationTweak(ILogger<DeliveryOptimizationTweak>? log = null)
        : this(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), DefaultPolicyPath, log) { }

    /// <summary>Test seam: policy-shaped tree under another root (not disposed here).</summary>
    internal DeliveryOptimizationTweak(RegistryKey root, string path, ILogger<DeliveryOptimizationTweak>? log = null)
    {
        _root = root;
        _path = path;
        _log = log;
    }

    public TweakInfo Info { get; } = new("net.deliveryopt", TweakCategory.Network, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => true;

    private static int? ReadDword(RegistryKey? key, string name) => key?.GetValue(name) is int v ? v : null;

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        using var key = _root.OpenSubKey(_path, false);
        var payload = new DoPayload(ReadDword(key, Background), ReadDword(key, Foreground));
        return Task.FromResult(new TweakSnapshot(Info.Id, JsonSerializer.Serialize(payload), null));
    }

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        using var key = _root.CreateSubKey(_path, true);
        key.SetValue(Background, LimitPercent, RegistryValueKind.DWord);
        key.SetValue(Foreground, LimitPercent, RegistryValueKind.DWord);
        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var old = JsonSerializer.Deserialize<DoPayload>(snapshot.PayloadJson)!;
            using var key = _root.OpenSubKey(_path, true);
            if (key is null) return Task.FromResult(RestoreResult.Restored);

            var results = new[]
            {
                RestoreOne(key, Background, old.OldBackground),
                RestoreOne(key, Foreground, old.OldForeground),
            };
            if (key.ValueCount == 0 && key.SubKeyCount == 0)
            {
                key.Dispose();
                _root.DeleteSubKey(_path, false);
            }

            return Task.FromResult(results.Contains(RestoreResult.SkippedUserChanged)
                ? RestoreResult.SkippedUserChanged
                : RestoreResult.Restored);
        }
        catch (Exception e)
        {
            _log?.LogWarning(e, "Delivery Optimization restore failed");
            return Task.FromResult(RestoreResult.Failed);
        }
    }

    /// <summary>Compare-based: only touch a value that still holds what Apply wrote.</summary>
    private static RestoreResult RestoreOne(RegistryKey key, string name, int? old)
    {
        var current = ReadDword(key, name);
        if (current != LimitPercent) return current == old ? RestoreResult.Restored : RestoreResult.SkippedUserChanged;
        if (old is { } v) key.SetValue(name, v, RegistryValueKind.DWord);
        else key.DeleteValue(name, false);
        return RestoreResult.Restored;
    }
}
