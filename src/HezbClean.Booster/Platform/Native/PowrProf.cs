using System.Runtime.InteropServices;

namespace HezbClean.Booster.Platform.Native;

internal static unsafe partial class PowrProf
{
    public const uint AccessScheme = 16;
    public const uint ErrorMoreData = 234;
    public const uint ErrorNoMoreItems = 259;

    [LibraryImport("powrprof.dll")] public static partial uint PowerGetActiveScheme(nint root, out nint activeGuid);
    [LibraryImport("powrprof.dll")] public static partial uint PowerSetActiveScheme(nint root, in Guid scheme);
    [LibraryImport("powrprof.dll")] public static partial uint PowerEnumerate(nint root, Guid* scheme, Guid* sub,
        uint accessFlags, uint index, byte* buffer, ref uint bufferSize);
    [LibraryImport("powrprof.dll")] public static partial uint PowerDuplicateScheme(nint root, in Guid source, ref nint dest);
    [LibraryImport("powrprof.dll")] public static partial uint PowerDeleteScheme(nint root, in Guid scheme);
    [LibraryImport("powrprof.dll")] public static partial uint PowerReadACValueIndex(nint root, in Guid scheme,
        in Guid sub, in Guid setting, out uint value);
    [LibraryImport("powrprof.dll")] public static partial uint PowerReadDCValueIndex(nint root, in Guid scheme,
        in Guid sub, in Guid setting, out uint value);
    [LibraryImport("powrprof.dll")] public static partial uint PowerWriteACValueIndex(nint root, in Guid scheme,
        in Guid sub, in Guid setting, uint value);
    [LibraryImport("powrprof.dll")] public static partial uint PowerWriteDCValueIndex(nint root, in Guid scheme,
        in Guid sub, in Guid setting, uint value);
    [LibraryImport("powrprof.dll")] public static partial uint PowerReadFriendlyName(nint root, in Guid scheme,
        Guid* sub, Guid* setting, byte* buffer, ref uint bufferSize);
    [LibraryImport("powrprof.dll")] public static partial uint PowerWriteFriendlyName(nint root, in Guid scheme,
        Guid* sub, Guid* setting, byte* buffer, uint bufferSize);

    // Undocumented (absent on Windows 10): callers must catch EntryPointNotFoundException.
    [LibraryImport("powrprof.dll")] public static partial uint PowerSetActiveOverlayScheme(Guid overlay);
    [LibraryImport("powrprof.dll")] public static partial uint PowerGetEffectiveOverlayScheme(out Guid overlay);

    [LibraryImport("kernel32.dll")] public static partial nint LocalFree(nint mem);
}
