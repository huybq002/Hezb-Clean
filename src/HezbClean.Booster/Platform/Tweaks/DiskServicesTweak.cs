using System.ServiceProcess;
using System.Text.Json;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>Seam over the Service Control Manager so the tweak is testable without admin.</summary>
internal interface IServiceControl
{
    bool IsRunning(string name);
    void Stop(string name);
    void Start(string name);
}

internal sealed class WindowsServiceControl : IServiceControl
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    public bool IsRunning(string name)
    {
        try
        {
            using var s = new ServiceController(name);
            return s.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;
        }
        catch (InvalidOperationException) { return false; } // service not installed
    }

    public void Stop(string name)
    {
        using var s = new ServiceController(name);
        if (s.Status == ServiceControllerStatus.Stopped) return;
        s.Stop();
        s.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
    }

    public void Start(string name)
    {
        using var s = new ServiceController(name);
        if (s.Status == ServiceControllerStatus.Running) return;
        s.Start();
        s.WaitForStatus(ServiceControllerStatus.Running, Wait);
    }
}

internal sealed record DiskServicesPayload(List<string> WasRunning);

/// <summary>
/// B7: pauses SysMain (Superfetch) and Windows Search while gaming, only on machines whose system drive is an HDD,
/// then starts again the ones that were running. Needs administrator rights. The list is fixed: no other service
/// is ever touched.
/// </summary>
public sealed class DiskServicesTweak : ITweak
{
    internal static readonly string[] Services = ["SysMain", "WSearch"];

    private readonly IServiceControl _services;
    private readonly ILogger<DiskServicesTweak>? _log;

    public DiskServicesTweak(ILogger<DiskServicesTweak>? log = null) : this(new WindowsServiceControl(), log) { }

    internal DiskServicesTweak(IServiceControl services, ILogger<DiskServicesTweak>? log = null)
    {
        _services = services;
        _log = log;
    }

    public TweakInfo Info { get; } = new("boost.diskservices", TweakCategory.Boost, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => hw.SystemDiskIsHdd;

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        var running = Services.Where(_services.IsRunning).ToList();
        return Task.FromResult(new TweakSnapshot(Info.Id, JsonSerializer.Serialize(new DiskServicesPayload(running)), null));
    }

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        foreach (var name in Services.Where(_services.IsRunning))
        {
            ct.ThrowIfCancellationRequested();
            _services.Stop(name);
        }

        return Task.CompletedTask;
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<DiskServicesPayload>(snapshot.PayloadJson) ?? new([]);
            var failed = false;
            foreach (var name in payload.WasRunning.Where(n => Services.Contains(n)))
            {
                if (_services.IsRunning(name)) continue; // already running again (user or Windows)
                try { _services.Start(name); }
                catch (Exception e)
                {
                    failed = true;
                    _log?.LogWarning(e, "Could not start {Service} again", name);
                }
            }

            return Task.FromResult(failed ? RestoreResult.Failed : RestoreResult.Restored);
        }
        catch (Exception e)
        {
            _log?.LogWarning(e, "Disk services restore failed");
            return Task.FromResult(RestoreResult.Failed);
        }
    }
}
