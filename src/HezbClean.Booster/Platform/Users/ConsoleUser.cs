using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace HezbClean.Booster.Platform.Users;

/// <summary>
/// Resolves the interactively logged-on (console) user. The service runs as SYSTEM, so it asks the
/// active console session for its user token (WTSQueryUserToken needs SYSTEM). When the current
/// process is NOT SYSTEM (dev runs, tests) there is no session to query, so GetSid falls back to the
/// SID of the current Windows identity and GetToken returns null.
/// </summary>
public sealed partial class ConsoleUser
{
    private const uint NoSession = 0xFFFFFFFF;
    private readonly Func<string?>? _sidOverride;

    public ConsoleUser() { }

    /// <summary>Test seam: fixes the SID result (e.g. null = nobody logged on).</summary>
    internal ConsoleUser(Func<string?> sidOverride) => _sidOverride = sidOverride;

    /// <summary>SID string of the console user, or null when nobody is logged on at the console.</summary>
    public string? GetSid()
    {
        if (_sidOverride is not null) return _sidOverride();
        if (!IsSystem()) return WindowsIdentity.GetCurrent().User?.Value;
        using var token = GetToken();
        if (token is null) return null;
        // WindowsIdentity(IntPtr) duplicates the token, so both handles are disposed independently.
        using var identity = new WindowsIdentity(token.DangerousGetHandle());
        return identity.User?.Value;
    }

    /// <summary>
    /// Primary token of the console user (caller disposes). Null when nobody is logged on or when the
    /// process is not SYSTEM (the query would fail with access denied).
    /// </summary>
    public SafeAccessTokenHandle? GetToken()
    {
        if (_sidOverride is not null || !IsSystem()) return null;
        var session = WTSGetActiveConsoleSessionId();
        if (session == NoSession) return null;
        if (!WTSQueryUserToken(session, out var raw) || raw == 0) return null;
        return new SafeAccessTokenHandle(raw);
    }

    private static bool IsSystem()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.IsSystem;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint WTSGetActiveConsoleSessionId();

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQueryUserToken(uint sessionId, out nint token);
}
