using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace HezbClean.Booster.Platform.Native;

/// <summary>Page counts of SYSTEM_MEMORY_LIST_INFORMATION (class 80), converted to bytes.</summary>
internal readonly record struct MemoryLists(long FreeBytes, long ZeroBytes, long StandbyBytes);

[InlineArray(8)]
internal struct PageCounts8
{
    private nuint _first;
}

/// <summary>
/// ZeroPageCount, FreePageCount, ModifiedPageCount, ModifiedNoWritePageCount, BadPageCount,
/// PageCountByPriority[8], RepurposedPagesByPriority[8], ModifiedPageCountPageFile (all SIZE_T).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SystemMemoryListInformation
{
    public nuint ZeroPageCount;
    public nuint FreePageCount;
    public nuint ModifiedPageCount;
    public nuint ModifiedNoWritePageCount;
    public nuint BadPageCount;
    public PageCounts8 PageCountByPriority;
    public PageCounts8 RepurposedPagesByPriority;
    public nuint ModifiedPageCountPageFile;
}

internal static partial class Ntdll
{
    public const int SystemMemoryListInformationClass = 80;
    public const int MemoryPurgeStandbyList = 4;
    public const int MemoryFlushModifiedList = 3;

    [LibraryImport("ntdll.dll")]
    public static partial int NtQuerySystemInformation(int infoClass, ref SystemMemoryListInformation info,
        int length, out int returnLength);

    [LibraryImport("ntdll.dll")]
    public static partial int NtSetSystemInformation(int infoClass, ref int info, int length);
}

internal static partial class Advapi32
{
    public const uint TokenAdjustPrivileges = 0x20;
    public const uint TokenQuery = 0x8;
    public const uint SePrivilegeEnabled = 2;
    public const int ErrorNotAllAssigned = 1300;

    // Native TOKEN_PRIVILEGES: Count@0, LUID@4 (4-aligned), Attributes@12, size 16. Pack=4 keeps the long at offset 4.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public long Luid;
        public uint Attributes;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LookupPrivilegeValue(string? system, string name, out long luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TokenPrivileges newState, int bufferLength, nint previous, nint returnLength);
}

internal static partial class Kernel32Handle
{
    [LibraryImport("kernel32.dll")] public static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint h);
}
