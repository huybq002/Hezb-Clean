using System.Runtime.InteropServices;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Memory;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Native;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>Seam over the real memory-list syscalls so the loop is testable without admin.</summary>
internal interface IMemoryApi
{
    MemoryLists Query();
    bool TryEnablePrivilege();
    bool TryPurge(out int ntStatus);
}

internal static class MemoryApi
{
    /// <summary>Works without elevation. Throws on a failing NTSTATUS.</summary>
    public static MemoryLists Query()
    {
        var info = new SystemMemoryListInformation();
        var status = Ntdll.NtQuerySystemInformation(Ntdll.SystemMemoryListInformationClass, ref info,
            Marshal.SizeOf<SystemMemoryListInformation>(), out _);
        if (status < 0) throw new InvalidOperationException($"NtQuerySystemInformation failed: 0x{status:X8}");

        long page = Environment.SystemPageSize;
        ulong standby = 0;
        for (var i = 0; i < 8; i++) standby += info.PageCountByPriority[i];
        return new MemoryLists((long)info.FreePageCount * page, (long)info.ZeroPageCount * page, (long)standby * page);
    }
}

internal sealed class RealMemoryApi : IMemoryApi
{
    public MemoryLists Query() => MemoryApi.Query();

    public bool TryEnablePrivilege()
    {
        if (!Advapi32.OpenProcessToken(Kernel32Handle.GetCurrentProcess(),
                Advapi32.TokenAdjustPrivileges | Advapi32.TokenQuery, out var token)) return false;
        try
        {
            if (!Advapi32.LookupPrivilegeValue(null, "SeProfileSingleProcessPrivilege", out var luid)) return false;
            var tp = new Advapi32.TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = Advapi32.SePrivilegeEnabled };
            if (!Advapi32.AdjustTokenPrivileges(token, false, ref tp, Marshal.SizeOf<Advapi32.TokenPrivileges>(), 0, 0)) return false;
            // AdjustTokenPrivileges "succeeds" with ERROR_NOT_ALL_ASSIGNED when the token lacks the privilege.
            return Marshal.GetLastPInvokeError() != Advapi32.ErrorNotAllAssigned;
        }
        finally { Kernel32Handle.CloseHandle(token); }
    }

    public bool TryPurge(out int ntStatus) => TryCommand(Ntdll.MemoryPurgeStandbyList, out ntStatus);

    /// <summary>Any SYSTEM_MEMORY_LIST_COMMAND (flush modified list, purge standby list...).</summary>
    public bool TryCommand(int memoryListCommand, out int ntStatus)
    {
        var command = memoryListCommand;
        ntStatus = Ntdll.NtSetSystemInformation(Ntdll.SystemMemoryListInformationClass, ref command, sizeof(int));
        return ntStatus >= 0;
    }
}

/// <summary>B5: purges the standby list while free memory is low and standby is large. Nothing to undo.</summary>
public sealed class StandbyPurgeTweak : ITweak, IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);
    private const string EmptyPayload = "{}";

    private readonly TimeProvider time;
    private readonly IMemoryApi api;
    private readonly ILogger<StandbyPurgeTweak>? log;
    private readonly StandbyPurgePolicy policy;
    private readonly object gate = new();
    private CancellationTokenSource? cts;
    private Task? loop;
    private bool privilegeEnabled, privilegeDead;
    private long lastLogTimestamp;
    private bool hasLogged;

    public StandbyPurgeTweak(TimeProvider time, ILogger<StandbyPurgeTweak>? log = null)
        : this(time, new RealMemoryApi(), log) { }

    internal StandbyPurgeTweak(TimeProvider time, IMemoryApi api, ILogger<StandbyPurgeTweak>? log = null)
    {
        this.time = time; this.api = api; this.log = log;
        policy = new StandbyPurgePolicy(time);
    }

    public TweakInfo Info { get; } = new("boost.standby", TweakCategory.Boost, TweakScope.Session, RiskLevel.Low, false);

    public bool IsApplicable(HardwareProfile hw) => true;

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct) =>
        Task.FromResult(new TweakSnapshot(Info.Id, EmptyPayload, null));

    public Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        lock (gate)
        {
            if (loop is not null) return Task.CompletedTask;
            var source = new CancellationTokenSource();
            cts = source;
            loop = Task.Run(() => RunAsync(source.Token));
        }
        return Task.CompletedTask;
    }

    public async Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        await StopAsync();
        return RestoreResult.Restored;
    }

    public void Dispose() => StopAsync().GetAwaiter().GetResult();

    private async Task StopAsync()
    {
        CancellationTokenSource? source; Task? running;
        lock (gate)
        {
            source = cts; running = loop;
            cts = null; loop = null;
        }
        if (source is null) return;
        source.Cancel();
        try { if (running is not null) await running.WaitAsync(StopTimeout); }
        catch (Exception ex) { log?.LogWarning(ex, "Standby purge loop did not stop cleanly"); }
        finally { source.Dispose(); }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(Interval, time, ct); }
            catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested) return;
            await TickAsync(api);
        }
    }

    /// <summary>One loop iteration. Never throws. True only when a purge ran and succeeded.</summary>
    internal Task<bool> TickAsync(IMemoryApi memory)
    {
        try
        {
            var m = memory.Query();
            if (!policy.ShouldPurge(m.FreeBytes + m.ZeroBytes, m.StandbyBytes) || privilegeDead)
                return Task.FromResult(false);

            if (!privilegeEnabled)
            {
                if (!memory.TryEnablePrivilege())
                {
                    privilegeDead = true;
                    log?.LogWarning("SeProfileSingleProcessPrivilege unavailable; standby purge disabled for this session");
                    return Task.FromResult(false);
                }
                privilegeEnabled = true;
            }

            if (memory.TryPurge(out var status))
            {
                policy.RecordPurge(); // only after success: a failure must not start the cooldown
                log?.LogDebug("Standby list purged (free {Free} B, standby {Standby} B)", m.FreeBytes + m.ZeroBytes, m.StandbyBytes);
                return Task.FromResult(true);
            }
            LogRateLimited($"Standby purge failed: NTSTATUS 0x{status:X8}", null);
        }
        catch (Exception ex)
        {
            LogRateLimited("Standby tick failed", ex);
        }
        return Task.FromResult(false);
    }

    private void LogRateLimited(string message, Exception? ex)
    {
        lock (gate)
        {
            var now = time.GetTimestamp();
            if (hasLogged && time.GetElapsedTime(lastLogTimestamp, now) < LogEvery) return;
            hasLogged = true; lastLogTimestamp = now;
        }
        log?.LogWarning(ex, "{Message}", message);
    }
}
