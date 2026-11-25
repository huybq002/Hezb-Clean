using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using HezbClean.Booster.Core.Network;

namespace HezbClean.Booster.Platform.Network;

/// <summary>N6: pings the default gateway (Wi-Fi health) and one target (internet) once per second.</summary>
public sealed class PingMonitor(TimeProvider time) : IDisposable
{
    private readonly object _gate = new();
    private readonly PingStats _gateway = new();
    private readonly PingStats _target = new();
    private CancellationTokenSource? _cts;

    public PingSummary Gateway => _gateway.Summarize(time.GetUtcNow());
    public PingSummary Target => _target.Summarize(time.GetUtcNow());
    /// <summary>Round-trip of the most recent reply in milliseconds, null when the last ping was lost or none ran.</summary>
    public double? LastGatewayMs { get; private set; }
    public double? LastTargetMs { get; private set; }
    public bool IsRunning { get { lock (_gate) return _cts is not null; } }

    public void Start(string target)
    {
        lock (_gate)
        {
            if (_cts is not null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => LoopAsync(target, token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _cts;
            _cts = null;
        }

        cts?.Cancel();
        cts?.Dispose();
    }

    public void Dispose() => Stop();

    /// <summary>First IPv4 gateway of an up interface that is not loopback/tunnel, or null.</summary>
    internal static IPAddress? DefaultGateway()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        }
        catch
        {
            return null;
        }
    }

    private async Task LoopAsync(string target, CancellationToken ct)
    {
        using var ping = new Ping();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var gateway = DefaultGateway();
        IPAddress? targetAddress = IPAddress.TryParse(target, out var parsed) ? parsed : null;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (targetAddress is null)
                {
                    try
                    {
                        targetAddress = (await Dns.GetHostAddressesAsync(target, ct).ConfigureAwait(false))
                            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { /* retry next second */ }
                }

                if (gateway is not null)
                {
                    var sample = await Sample(ping, gateway).ConfigureAwait(false);
                    _gateway.Add(sample);
                    LastGatewayMs = sample.RttMs;
                }

                if (targetAddress is not null)
                {
                    var sample = await Sample(ping, targetAddress).ConfigureAwait(false);
                    _target.Add(sample);
                    LastTargetMs = sample.RttMs;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<PingSample> Sample(Ping ping, IPAddress address)
    {
        try
        {
            var reply = await ping.SendPingAsync(address, 1000).ConfigureAwait(false);
            return new PingSample(time.GetUtcNow(), reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
        }
        catch
        {
            return new PingSample(time.GetUtcNow(), null);
        }
    }
}
