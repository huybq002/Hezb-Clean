using System.Text.Json;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Native;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

internal sealed record WlanScanEntry(Guid Interface, bool? OldBackgroundScan, bool? OldMediaStreaming);

internal sealed record WlanScanPayload(List<WlanScanEntry> Entries);

/// <summary>
/// N2: stops background Wi-Fi scanning and turns on media streaming mode for every connected adapter.
/// Windows only keeps these settings while the WLAN client handle is open, so the handle is held for the
/// whole session; closing it (Restore, Dispose or a crash) reverts them by itself.
/// </summary>
public sealed class WlanScanTweak(ILogger<WlanScanTweak>? log = null) : ITweak, IDisposable
{
    private readonly object _gate = new();
    private WlanClient? _client;

    public TweakInfo Info { get; } = new("net.wifiscan", TweakCategory.Network, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => hw.HasWifi;

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        lock (_gate)
        {
            CloseClient();
            _client = WlanClient.Open();
            var entries = _client.ConnectedInterfaces()
                .Select(i => new WlanScanEntry(i,
                    _client.GetBool(i, WlanOpcode.BackgroundScanEnabled),
                    _client.GetBool(i, WlanOpcode.MediaStreamingMode)))
                .ToList();
            return Task.FromResult(new TweakSnapshot(Info.Id, JsonSerializer.Serialize(new WlanScanPayload(entries)), null));
        }
    }

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        lock (_gate)
        {
            var client = _client ?? throw new InvalidOperationException("WLAN client is not open");
            var supported = false;
            foreach (var itf in client.ConnectedInterfaces())
            {
                var scanOff = client.SetBool(itf, WlanOpcode.BackgroundScanEnabled, false)
                              && client.GetBool(itf, WlanOpcode.BackgroundScanEnabled) == false;
                var streaming = client.SetBool(itf, WlanOpcode.MediaStreamingMode, true)
                                && client.GetBool(itf, WlanOpcode.MediaStreamingMode) == true;
                supported |= scanOff || streaming;
                if (!scanOff && !streaming)
                    log?.LogWarning("Wi-Fi adapter {Adapter} ignored background scan / streaming mode", itf);
            }

            if (!supported)
            {
                CloseClient();
                throw new InvalidOperationException("Unsupported by the Wi-Fi driver");
            }
        }

        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        lock (_gate)
        {
            try
            {
                if (_client is not null)
                {
                    var payload = JsonSerializer.Deserialize<WlanScanPayload>(snapshot.PayloadJson);
                    foreach (var e in payload?.Entries ?? [])
                    {
                        if (e.OldBackgroundScan is { } scan) _client.SetBool(e.Interface, WlanOpcode.BackgroundScanEnabled, scan);
                        if (e.OldMediaStreaming is { } media) _client.SetBool(e.Interface, WlanOpcode.MediaStreamingMode, media);
                    }
                }

                // No handle (crash recovery): the settings already died with the old handle.
                return Task.FromResult(RestoreResult.Restored);
            }
            catch (Exception e)
            {
                log?.LogWarning(e, "Wi-Fi scan restore failed");
                return Task.FromResult(RestoreResult.Failed);
            }
            finally
            {
                CloseClient();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) CloseClient();
    }

    private void CloseClient()
    {
        _client?.Dispose();
        _client = null;
    }
}
