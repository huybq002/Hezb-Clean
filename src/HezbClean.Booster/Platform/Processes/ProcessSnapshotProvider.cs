using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using HezbClean.Booster.Core.Processes;

namespace HezbClean.Booster.Platform.Processes;

/// <summary>
/// Builds <see cref="ProcessInfo"/> rows for the classifier. Handles are opened with
/// PROCESS_QUERY_LIMITED_INFORMATION only, and never for pids in <c>skipPids</c> (the running game and its
/// children), so nothing here ever touches a game process.
/// </summary>
public sealed partial class ProcessSnapshotProvider
{
    private const uint QueryLimited = 0x1000;
    private const uint TokenQuery = 0x0008;
    private readonly Dictionary<string, string?> _company = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string>? _antivirus;

    public IReadOnlyList<ProcessInfo> Snapshot(IReadOnlySet<int> skipPids)
    {
        var parents = ParentMap();
        var result = new List<ProcessInfo>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id <= 4 || skipPids.Contains(p.Id)) continue; // checked BEFORE any handle is opened
                var path = ImagePath(p.Id, out var sid);
                result.Add(new ProcessInfo(p.Id, parents.GetValueOrDefault(p.Id), p.ProcessName, path,
                    SafeSession(p), sid, p.SessionId == 0, IsWindowsBinary(path), Company(path)));
            }
        }

        return result;
    }

    /// <summary>Roots plus every descendant, from the toolhelp parent map (no process handles).</summary>
    public IReadOnlySet<int> WithDescendants(IEnumerable<int> roots)
    {
        var set = new HashSet<int>(roots);
        var parents = ParentMap();
        bool grew;
        do
        {
            grew = false;
            foreach (var (pid, parent) in parents)
                if (set.Contains(parent) && set.Add(pid)) grew = true;
        } while (grew);

        return set;
    }

    /// <summary>Executable names of installed antivirus products (Windows Security Center), cached.</summary>
    public IReadOnlySet<string> AntivirusExeNames()
    {
        if (_antivirus is not null) return _antivirus;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2",
                "SELECT pathToSignedProductExe FROM AntiVirusProduct");
            foreach (ManagementBaseObject o in searcher.Get())
                if (o["pathToSignedProductExe"] is string exe && exe.Length > 0)
                    names.Add(ProcessRules.NormalizeName(Path.GetFileName(exe)));
        }
        catch
        {
            // no Security Center (server SKU): rely on the name lists
        }

        return _antivirus = names;
    }

    private static int SafeSession(Process p)
    {
        try { return p.SessionId; } catch { return 0; }
    }

    /// <summary>Under %SystemRoot% or WindowsApps\Microsoft.*: treated as a Windows component.</summary>
    private static bool IsWindowsBinary(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (path.StartsWith(windir + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", "Microsoft.");
        return path.StartsWith(apps, StringComparison.OrdinalIgnoreCase);
    }

    private string? Company(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (_company.TryGetValue(path, out var cached)) return cached;
        string? company = null;
        try { company = FileVersionInfo.GetVersionInfo(path).CompanyName; } catch { }
        return _company[path] = company;
    }

    private static string? ImagePath(int pid, out string? sid)
    {
        sid = null;
        var handle = OpenProcess(QueryLimited, false, (uint)pid);
        if (handle == 0) return null;
        try
        {
            sid = UserSid(handle);
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    private static unsafe string? UserSid(nint process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token)) return null;
        try
        {
            GetTokenInformation(token, 1 /* TokenUser */, null, 0, out var needed);
            if (needed == 0) return null;
            var buffer = new byte[needed];
            fixed (byte* p = buffer)
            {
                if (!GetTokenInformation(token, 1, p, needed, out _)) return null;
                return new SecurityIdentifier(*(nint*)p).Value; // TOKEN_USER starts with the SID pointer
            }
        }
        catch { return null; }
        finally { CloseHandle(token); }
    }

    private static Dictionary<int, int> ParentMap()
    {
        var map = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == -1 || snap == 0) return map;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (!Process32First(snap, ref entry)) return map;
            do { map[(int)entry.ProcessId] = (int)entry.ParentProcessId; }
            while (Process32Next(snap, ref entry));
        }
        finally { CloseHandle(snap); }

        return map;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint process, uint flags, [Out] char[] name, ref uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(nint token, int infoClass, byte* info, uint length, out uint needed);
}
