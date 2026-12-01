using System.Diagnostics;
using System.Runtime.InteropServices;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Processes;
using HezbClean.Booster.Platform.Native;
using HezbClean.Booster.Platform.Processes;
using HezbClean.Booster.Platform.Tweaks;
using Microsoft.Win32;

namespace HezbClean.Booster.Hosting;

/// <summary>A running app offered in the refresh preview.</summary>
public sealed record RefreshApp(int Pid, string Name, string Path, long StartTicks, bool Windowless);

/// <summary>Everything the user can review before a refresh runs.</summary>
public sealed record RefreshPreview(
    IReadOnlyList<RefreshApp> AutoClose,
    IReadOnlyList<RefreshApp> Other,
    MetricsSample Before,
    int ProcessCount,
    TimeSpan Uptime,
    bool RebootPending);

public sealed record RefreshOptions(
    bool CloseAutoCloseGroup = true,
    bool TrimMemory = true,
    bool FlushDns = true,
    bool RestartExplorer = false);

public sealed record RefreshReport(
    MetricsSample Before, MetricsSample After,
    int ProcessesBefore, int ProcessesAfter,
    int Closed, int ForceEnded, int Refused,
    bool MemoryPurged, bool DnsFlushed, bool ExplorerRestarted,
    TimeSpan Uptime, bool RebootAdvised)
{
    public double FreedMb => Math.Max(0, After.AvailableMb - Before.AvailableMb);
}

/// <summary>
/// One-shot "feel like a restart" cleanup (spec 8.5). It closes only what the classifier allows, never touches
/// the Protected group, and trims memory. It cannot replace a real reboot, and the report says so.
/// </summary>
public sealed partial class RefreshService
{
    private const uint SetQuota = 0x0100, QueryLimited = 0x1000;
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RebootSuggestAfter = TimeSpan.FromDays(7);

    private readonly ProcessRules _rules = ProcessRules.LoadEmbedded();
    private readonly ProcessSnapshotProvider _provider = new();
    private readonly SystemMetrics _metrics = new();
    private readonly ProcessWatcher _watcher;
    private readonly ConsoleSidProvider _sid;

    public RefreshService(ProcessWatcher watcher, Func<string?> consoleSid)
    {
        _watcher = watcher;
        _sid = new ConsoleSidProvider(consoleSid);
    }

    public RefreshPreview Preview(Settings settings)
    {
        _metrics.Sample(); // prime the CPU delta; memory is read on the second call
        var before = _metrics.Sample();
        var (autoClose, other) = Groups(settings);
        return new RefreshPreview(autoClose, other, before, Process.GetProcesses().Length,
            TimeSpan.FromMilliseconds(Environment.TickCount64), RebootPending());
    }

    public Task<RefreshReport> RunAsync(Settings settings, RefreshOptions options, IReadOnlyCollection<int> forceClosePids,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        _metrics.Sample();
        var before = _metrics.Sample();
        var processesBefore = Process.GetProcesses().Length;
        var (autoClose, other) = Groups(settings);
        int closed = 0, forced = 0, refused = 0;

        var toClose = new List<(RefreshApp App, bool Force)>();
        if (options.CloseAutoCloseGroup) toClose.AddRange(autoClose.Select(a => (a, a.Windowless)));
        // Apps from "the rest" only when the user ticked them in the confirmed list.
        toClose.AddRange(other.Where(a => forceClosePids.Contains(a.Pid)).Select(a => (a, true)));

        foreach (var (app, force) in toClose)
        {
            ct.ThrowIfCancellationRequested();
            switch (await CloseAsync(app, force).ConfigureAwait(false))
            {
                case CloseOutcome.Closed: closed++; break;
                case CloseOutcome.ForceEnded: forced++; break;
                case CloseOutcome.Refused: refused++; break;
            }
        }

        var purged = false;
        if (options.TrimMemory)
        {
            TrimWorkingSets(settings);
            purged = PurgeSystemLists();
        }

        var dns = options.FlushDns && SafeDnsFlush();
        var explorer = options.RestartExplorer && RestartExplorer();

        await Task.Delay(1200, ct).ConfigureAwait(false); // let the memory manager settle before measuring
        _metrics.Sample();
        var after = _metrics.Sample();
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new RefreshReport(before, after, processesBefore, Process.GetProcesses().Length,
            closed, forced, refused, purged, dns, explorer, uptime,
            uptime > RebootSuggestAfter || RebootPending());
    }, ct);

    // ---- grouping ----

    private (List<RefreshApp> AutoClose, List<RefreshApp> Other) Groups(Settings settings)
    {
        var games = settings.Games.Select(g => PathNormalizer.TryNormalize(g.ExePath)).Where(n => n is not null).ToHashSet();
        var gamePids = _watcher.Snapshot()
            .Where(p => PathNormalizer.TryNormalize(p.ExePath) is { } n && games.Contains(n))
            .Select(p => p.Pid);
        var skip = _provider.WithDescendants(gamePids);
        var ctx = new ClassifyContext(skip, HezbClean.Booster.Platform.Audio.AudioSessions.ActivePids(), _provider.AntivirusExeNames(),
            _sid.Get() ?? "", settings.AutoCloseAdded, settings.AutoCloseRemoved);
        var classifier = new ProcessClassifier(_rules);

        var autoClose = new List<RefreshApp>();
        var other = new List<RefreshApp>();
        foreach (var p in _provider.Snapshot(skip))
        {
            var category = classifier.Classify(p, ctx);
            if (category == ProcessCategory.Protected || p.Pid == Environment.ProcessId) continue;
            long start;
            try { using var proc = Process.GetProcessById(p.Pid); start = proc.StartTime.Ticks; }
            catch { continue; }
            var app = new RefreshApp(p.Pid, p.Name, p.ExePath!, start, _rules.IsWindowless(p.Name));
            (category == ProcessCategory.AutoClose ? autoClose : other).Add(app);
        }

        return (autoClose, other);
    }

    // ---- actions ----

    private enum CloseOutcome { Closed, ForceEnded, Refused, Gone }

    private static async Task<CloseOutcome> CloseAsync(RefreshApp app, bool force)
    {
        try
        {
            using var p = Process.GetProcessById(app.Pid);
            if (p.StartTime.Ticks != app.StartTicks) return CloseOutcome.Gone;
            if (p.MainWindowHandle != 0) p.CloseMainWindow();

            using var cts = new CancellationTokenSource(CloseWait);
            try
            {
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                return CloseOutcome.Closed;
            }
            catch (OperationCanceledException) when (p.HasExited) { return CloseOutcome.Closed; }
            catch (OperationCanceledException) { }

            if (!force) return CloseOutcome.Refused;
            p.Kill();
            return CloseOutcome.ForceEnded;
        }
        catch
        {
            return CloseOutcome.Gone;
        }
    }

    /// <summary>EmptyWorkingSet on everything outside the Protected group (SET_QUOTA only, no VM rights).</summary>
    private void TrimWorkingSets(Settings settings)
    {
        var (autoClose, other) = Groups(settings);
        foreach (var app in autoClose.Concat(other))
        {
            var h = OpenProcess(SetQuota | QueryLimited, false, (uint)app.Pid);
            if (h == 0) continue;
            try { EmptyWorkingSet(h); }
            finally { CloseHandle(h); }
        }
    }

    /// <summary>Flush the modified list then purge standby. Needs administrator rights; returns false without them.</summary>
    private static bool PurgeSystemLists()
    {
        try
        {
            var api = new RealMemoryApi();
            if (!api.TryEnablePrivilege()) return false;
            var flushed = api.TryCommand(Ntdll.MemoryFlushModifiedList, out _);
            var purged = api.TryPurge(out _);
            return flushed || purged;
        }
        catch { return false; }
    }

    private static bool SafeDnsFlush()
    {
        try { return DnsFlushResolverCache(); }
        catch { return false; }
    }

    private static bool RestartExplorer()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                try { p.Kill(); }
                finally { p.Dispose(); }
            }

            // Windows restarts the shell itself; start it only if it did not, and never as admin.
            HezbClean.Booster.Platform.Processes.UnelevatedLauncher.EnsureExplorer(TimeSpan.FromSeconds(6));
            return true;
        }
        catch { return false; }
    }

    private static bool RebootPending()
    {
        try
        {
            using var cbs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            using var wu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            return cbs is not null || wu is not null;
        }
        catch { return false; }
    }

    private sealed class ConsoleSidProvider(Func<string?> get)
    {
        public string? Get() => get();
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("psapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyWorkingSet(nint process);

    [LibraryImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DnsFlushResolverCache();
}
