using System.Runtime.InteropServices;

namespace HezbClean.Booster.Core.Games;

public static partial class PathNormalizer
{
    /// <summary>GetFullPath + GetLongPathName (expands 8.3, fixes case; skipped if path absent) + ToUpperInvariant.</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return ToLong(full).ToUpperInvariant();
    }

    /// <summary>Like Normalize but returns null for blank or invalid paths instead of throwing.</summary>
    public static string? TryNormalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Normalize(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        { return null; }
    }

    private static string ToLong(string path)
    {
        var buf = new char[512];
        var n = GetLongPathNameW(path, buf, (uint)buf.Length);
        if (n > buf.Length)
        {
            buf = new char[n];
            n = GetLongPathNameW(path, buf, (uint)buf.Length);
        }
        return n == 0 || n > buf.Length ? path : new string(buf, 0, (int)n);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetLongPathNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint cchBuffer);
}
