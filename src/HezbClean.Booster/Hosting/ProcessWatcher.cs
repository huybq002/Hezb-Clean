using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using HezbClean.Booster.Core.Engine;

namespace HezbClean.Booster.Hosting;

/// <summary>
/// Read-only process snapshot. Image paths come from QueryFullProcessImageName on a handle opened
/// with PROCESS_QUERY_LIMITED_INFORMATION only: never a VM_* or write right, never a memory read, so
/// anti-cheat has nothing to flag. Not Process.MainModule (that needs PROCESS_VM_READ).
/// </summary>
public sealed partial class ProcessWatcher : IProcessLiveness
{
    private const uint QueryLimitedInformation = 0x1000;
    private readonly Dictionary<int, (DateTime Start, string Path)> _paths = new();
    private readonly object _gate = new();

    public bool IsAlive(int pid)
    {
        lock (_gate)
        {
            if (!_paths.TryGetValue(pid, out var known)) return false;
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.StartTime == known.Start;
            }
            catch (ArgumentException) { return false; }
            catch (Win32Exception) { return true; } // cannot tell; assume alive rather than restore early
            catch (InvalidOperationException) { return false; }
        }
    }

    /// <summary>
    /// Runs every 2 s while the app is open, also during a match. One NtQuerySystemInformation call
    /// returns every PID with its creation time (no handle per process); the image path is queried
    /// only for processes not seen before. Falls back to Process.GetProcesses if that call fails.
    /// </summary>
    public IReadOnlyList<(int Pid, string ExePath)> Snapshot()
    {
        var result = new List<(int, string)>();
        var seen = new HashSet<int>();
        lock (_gate)
        {
            foreach (var (pid, start) in Enumerate())
            {
                seen.Add(pid);
                if (pid <= 4) continue;

                if (!_paths.TryGetValue(pid, out var known) || known.Start != start)
                {
                    var path = QueryImagePath(pid);
                    known = (start, path ?? "");
                    _paths[pid] = known;
                }

                if (known.Path.Length > 0) result.Add((pid, known.Path));
            }

            foreach (var gone in _paths.Keys.Where(k => !seen.Contains(k)).ToList()) _paths.Remove(gone);
        }

        return result;
    }

    private static List<(int Pid, DateTime Start)> Enumerate()
    {
        var fast = NativeSnapshot();
        if (fast is not null) return fast;

        var list = new List<(int, DateTime)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try { list.Add((p.Id, p.StartTime)); }
                catch { /* exited or protected */ }
            }
        }
        return list;
    }

    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    /// <summary>SYSTEM_PROCESS_INFORMATION walk (x64 layout); null when unavailable.</summary>
    internal static unsafe List<(int Pid, DateTime Start)>? NativeSnapshot()
    {
        if (IntPtr.Size != 8) return null;
        var size = 512 * 1024;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + 64 * 1024);
                    continue;
                }
                if (status != 0) return null;

                var list = new List<(int, DateTime)>(400);
                var entry = (byte*)buffer;
                while (true)
                {
                    var next = *(uint*)entry;
                    var createTime = *(long*)(entry + 0x20);
                    var pid = (int)(long)*(nint*)(entry + 0x50);
                    // Idle (0) and System (4) have no creation time.
                    var start = createTime > 0 ? DateTime.FromFileTime(createTime) : DateTime.MinValue;
                    list.Add((pid, start));
                    if (next == 0) break;
                    entry += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    private static string? QueryImagePath(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (handle == 0) return null;
        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint process, uint flags, [Out] char[] name, ref uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
