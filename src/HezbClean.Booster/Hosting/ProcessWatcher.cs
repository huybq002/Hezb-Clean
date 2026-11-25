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

    public IReadOnlyList<(int Pid, string ExePath)> Snapshot()
    {
        var result = new List<(int, string)>();
        var seen = new HashSet<int>();
        lock (_gate)
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    seen.Add(p.Id);
                    if (p.Id <= 4) continue;
                    DateTime start;
                    try { start = p.StartTime; }
                    catch { continue; }

                    if (!_paths.TryGetValue(p.Id, out var known) || known.Start != start)
                    {
                        var path = QueryImagePath(p.Id);
                        known = (start, path ?? "");
                        _paths[p.Id] = known;
                    }

                    if (known.Path.Length > 0) result.Add((p.Id, known.Path));
                }
            }

            foreach (var gone in _paths.Keys.Where(k => !seen.Contains(k)).ToList()) _paths.Remove(gone);
        }

        return result;
    }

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
