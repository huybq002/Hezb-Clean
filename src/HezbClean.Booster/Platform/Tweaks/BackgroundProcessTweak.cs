using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using HezbClean.Booster.Core.Engine;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Hardware;
using HezbClean.Booster.Core.Processes;
using HezbClean.Booster.Core.Tweaks;
using HezbClean.Booster.Platform.Processes;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Platform.Tweaks;

public enum BackgroundMode { Deprioritize, AutoClose }

internal sealed record DeprioritizedProcess(int Pid, long StartTicks, int OldPriorityClass);

internal sealed record ClosedApp(int Pid, long StartTicks, string Path, string Arguments, bool Windowless);

internal sealed record BackgroundPayload(List<DeprioritizedProcess> Lowered, List<ClosedApp> Closed);

/// <summary>
/// B3 (Deprioritize): background apps get BelowNormal priority and a trimmed working set while the game runs.
/// B4 (AutoClose): updaters, cloud sync and chat apps from the default list are closed and reopened afterwards.
/// Only processes the classifier puts outside the Protected group are touched. Handles use no VM rights and are
/// never opened on the game, its launcher or its children.
/// </summary>
public sealed partial class BackgroundProcessTweak : ITweak
{
    private const uint SetInformation = 0x0200, SetQuota = 0x0100, QueryLimited = 0x1000;
    private const uint BelowNormal = 0x4000;
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);

    private readonly BackgroundMode _mode;
    private readonly ProcessRules _rules;
    private readonly ProcessSnapshotProvider _provider;
    private readonly IProcessLiveness _live;
    private readonly ILogger? _log;
    private BackgroundPayload _pending = new([], []);

    public BackgroundProcessTweak(BackgroundMode mode, ProcessRules rules, ProcessSnapshotProvider provider,
        IProcessLiveness live, ILogger? log = null)
    {
        _mode = mode;
        _rules = rules;
        _provider = provider;
        _live = live;
        _log = log;
        Info = mode == BackgroundMode.Deprioritize
            ? new TweakInfo("boost.deprioritize", TweakCategory.Boost, TweakScope.Session, RiskLevel.Low, false)
            : new TweakInfo("boost.autoclose", TweakCategory.Boost, TweakScope.Session, RiskLevel.Medium, false);
    }

    public TweakInfo Info { get; }

    public bool IsApplicable(HardwareProfile hw) => true;

    public Task<TweakSnapshot> CaptureAsync(TweakContext ctx, CancellationToken ct)
    {
        var lowered = new List<DeprioritizedProcess>();
        var closed = new List<ClosedApp>();
        var wanted = _mode == BackgroundMode.Deprioritize ? ProcessCategory.Other : ProcessCategory.AutoClose;

        foreach (var p in Targets(ctx, wanted))
        {
            try
            {
                using var proc = Process.GetProcessById(p.Pid);
                var start = proc.StartTime.Ticks;
                if (_mode == BackgroundMode.Deprioritize)
                {
                    var old = PriorityOf(p.Pid);
                    if (old is { } cls && cls != BelowNormal) lowered.Add(new DeprioritizedProcess(p.Pid, start, (int)cls));
                }
                else
                {
                    closed.Add(new ClosedApp(p.Pid, start, p.ExePath!, ArgumentsOf(p.Pid),
                        _rules.IsWindowless(p.Name)));
                }
            }
            catch
            {
                // process ended or cannot be inspected: leave it alone
            }
        }

        _pending = new BackgroundPayload(lowered, closed);
        return Task.FromResult(new TweakSnapshot(Info.Id, JsonSerializer.Serialize(_pending), ctx.ConsoleUserSid));
    }

    public async Task ApplyAsync(TweakContext ctx, CancellationToken ct)
    {
        if (_mode == BackgroundMode.Deprioritize)
        {
            // Trimming working sets only helps when RAM is short; with RAM to spare it just makes the
            // trimmed apps page back in (stutter) when the player alt-tabs.
            var trim = MemoryIsLow();
            foreach (var t in _pending.Lowered)
            {
                if (!SameProcess(t.Pid, t.StartTicks)) continue;
                SetPriorityAndTrim(t.Pid, trim);
            }

            return;
        }

        foreach (var app in _pending.Closed)
        {
            ct.ThrowIfCancellationRequested();
            await CloseAsync(app).ConfigureAwait(false);
        }
    }

    public Task<RestoreResult> RestoreAsync(TweakSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<BackgroundPayload>(snapshot.PayloadJson) ?? new([], []);
            if (_mode == BackgroundMode.Deprioritize)
            {
                foreach (var t in payload.Lowered)
                {
                    // Only give priority back to the same, still-running process that still has our value.
                    if (!SameProcess(t.Pid, t.StartTicks) || PriorityOf(t.Pid) != BelowNormal) continue;
                    SetPriority(t.Pid, (uint)t.OldPriorityClass);
                }
            }
            else
            {
                foreach (var app in payload.Closed) Relaunch(app);
            }

            return Task.FromResult(RestoreResult.Restored);
        }
        catch (Exception e)
        {
            _log?.LogWarning(e, "Background process restore failed");
            return Task.FromResult(RestoreResult.Failed);
        }
    }

    private IEnumerable<ProcessInfo> Targets(TweakContext ctx, ProcessCategory wanted)
    {
        var gamePids = new HashSet<int>();
        var normalized = ctx.ActiveGames.Select(g => PathNormalizer.TryNormalize(g.ExePath))
            .Where(n => n is not null).ToHashSet();
        foreach (var (pid, exe) in _live.Snapshot())
            if (PathNormalizer.TryNormalize(exe) is { } n && normalized.Contains(n)) gamePids.Add(pid);

        var skip = _provider.WithDescendants(gamePids);
        // Apps using audio (voice chat, music, OBS) are protected: slowing them makes calls crackle.
        var classify = new ClassifyContext(skip, HezbClean.Booster.Platform.Audio.AudioSessions.ActivePids(), _provider.AntivirusExeNames(),
            ctx.ConsoleUserSid ?? "", ctx.Settings.AutoCloseAdded, ctx.Settings.AutoCloseRemoved);
        var classifier = new ProcessClassifier(_rules);
        return _provider.Snapshot(skip).Where(p => classifier.Classify(p, classify) == wanted).ToList();
    }

    private static bool SameProcess(int pid, long startTicks)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.StartTime.Ticks == startTicks;
        }
        catch { return false; }
    }

    private async Task CloseAsync(ClosedApp app)
    {
        try
        {
            using var p = Process.GetProcessById(app.Pid);
            if (p.StartTime.Ticks != app.StartTicks) return;
            if (p.MainWindowHandle != 0) p.CloseMainWindow();
            if (await WaitExitAsync(p).ConfigureAwait(false)) return;

            // Apps with a window may hold unsaved work: only background helpers from the list are ended.
            if (app.Windowless)
            {
                p.Kill();
                _log?.LogInformation("Ended windowless helper {Path}", app.Path);
            }
            else
            {
                _log?.LogInformation("{Path} did not close; left running", app.Path);
            }
        }
        catch (Exception e)
        {
            _log?.LogWarning(e, "Could not close {Path}", app.Path);
        }
    }

    private static async Task<bool> WaitExitAsync(Process p)
    {
        using var cts = new CancellationTokenSource(CloseWait);
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { return p.HasExited; }
    }

    private void Relaunch(ClosedApp app)
    {
        try
        {
            if (SameProcess(app.Pid, app.StartTicks)) return; // never closed
            if (!File.Exists(app.Path)) return;
            if (Process.GetProcesses().Any(x => SafeName(x) == Path.GetFileNameWithoutExtension(app.Path))) return;
            // As the user, never as admin when the app was restarted elevated.
            if (!UnelevatedLauncher.Start(app.Path, app.Arguments, Path.GetDirectoryName(app.Path)))
                _log?.LogWarning("Could not reopen {Path}", app.Path);
        }
        catch (Exception e)
        {
            _log?.LogWarning(e, "Could not reopen {Path}", app.Path);
        }
    }

    private static string SafeName(Process p)
    {
        try { return p.ProcessName; } catch { return ""; }
    }

    /// <summary>Command line without the executable token (WMI; empty when unavailable).</summary>
    private static string ArgumentsOf(int pid)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (ManagementBaseObject o in searcher.Get())
            {
                var cmd = (o["CommandLine"] as string)?.TrimStart() ?? "";
                if (cmd.Length == 0) return "";
                var end = cmd[0] == '"' ? cmd.IndexOf('"', 1) + 1 : cmd.IndexOf(' ');
                return end <= 0 || end >= cmd.Length ? "" : cmd[end..].TrimStart();
            }
        }
        catch { }

        return "";
    }

    private static uint? PriorityOf(int pid)
    {
        var h = OpenProcess(QueryLimited, false, (uint)pid);
        if (h == 0) return null;
        try
        {
            var cls = GetPriorityClass(h);
            return cls == 0 ? null : cls;
        }
        finally { CloseHandle(h); }
    }

    private static void SetPriority(int pid, uint priorityClass)
    {
        var h = OpenProcess(SetInformation, false, (uint)pid);
        if (h == 0) return;
        try { SetPriorityClass(h, priorityClass); }
        finally { CloseHandle(h); }
    }

    private static void SetPriorityAndTrim(int pid, bool trim)
    {
        var h = OpenProcess(SetInformation | SetQuota, false, (uint)pid);
        if (h == 0) return;
        try
        {
            SetPriorityClass(h, BelowNormal);
            if (trim) EmptyWorkingSet(h);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Memory load at or above 85 %, or under 1.5 GB available.</summary>
    internal static bool MemoryIsLow()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status)) return false;
        return status.MemoryLoad >= 85 || status.AvailablePhysical < 1536UL * 1024 * 1024;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetPriorityClass(nint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(nint process, uint priorityClass);

    [LibraryImport("psapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyWorkingSet(nint process);
}
