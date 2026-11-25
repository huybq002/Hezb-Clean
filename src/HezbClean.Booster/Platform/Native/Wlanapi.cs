using System.Runtime.InteropServices;

namespace HezbClean.Booster.Platform.Native;

internal enum WlanOpcode : uint
{
    BackgroundScanEnabled = 2,   // wlan_intf_opcode_background_scan_enabled
    MediaStreamingMode = 3,      // wlan_intf_opcode_media_streaming_mode
}

/// <summary>
/// One open WLAN client session. The values set through <see cref="SetBool"/> only live as long as the
/// handle stays open, so the owner keeps this object for the whole session; Dispose (or a process crash)
/// closes the handle and Windows reverts the settings by itself.
/// </summary>
internal interface IWlanClient : IDisposable
{
    IReadOnlyList<Guid> ConnectedInterfaces();
    /// <summary>Null when the driver does not support the opcode.</summary>
    bool? GetBool(Guid itf, WlanOpcode op);
    /// <summary>False when the call failed (unsupported / access denied).</summary>
    bool SetBool(Guid itf, WlanOpcode op, bool value);
}

internal static unsafe partial class Wlanapi
{
    public const uint ClientVersion2 = 2;
    public const int StateConnected = 1;   // WLAN_INTERFACE_STATE.wlan_interface_state_connected

    [LibraryImport("wlanapi.dll")] public static partial uint WlanOpenHandle(uint clientVersion, nint reserved,
        out uint negotiatedVersion, out nint handle);
    [LibraryImport("wlanapi.dll")] public static partial uint WlanCloseHandle(nint handle, nint reserved);
    [LibraryImport("wlanapi.dll")] public static partial uint WlanEnumInterfaces(nint handle, nint reserved, out nint list);
    [LibraryImport("wlanapi.dll")] public static partial void WlanFreeMemory(nint memory);
    [LibraryImport("wlanapi.dll")] public static partial uint WlanSetInterface(nint handle, in Guid itf, uint opcode,
        uint dataSize, void* data, nint reserved);
    [LibraryImport("wlanapi.dll")] public static partial uint WlanQueryInterface(nint handle, in Guid itf, uint opcode,
        nint reserved, out uint dataSize, out nint data, out int valueType);
}

internal sealed unsafe class WlanClient : IWlanClient
{
    // WLAN_INTERFACE_INFO_LIST: DWORD count, DWORD index, then items.
    // WLAN_INTERFACE_INFO: GUID (16) + WCHAR[256] description (512) + DWORD state = 532 bytes.
    private const int ListHeader = 8, ItemSize = 532, StateOffset = 528;

    private nint _handle;

    private WlanClient(nint handle) => _handle = handle;

    /// <summary>Throws InvalidOperationException when the WLAN service is unavailable (no Wi-Fi / service stopped).</summary>
    public static WlanClient Open()
    {
        var rc = Wlanapi.WlanOpenHandle(Wlanapi.ClientVersion2, 0, out _, out var h);
        if (rc != 0) throw new InvalidOperationException($"WlanOpenHandle failed: {rc}");
        return new WlanClient(h);
    }

    public IReadOnlyList<Guid> ConnectedInterfaces()
    {
        var rc = Wlanapi.WlanEnumInterfaces(_handle, 0, out var list);
        if (rc != 0 || list == 0) return [];
        try
        {
            var count = *(int*)list;
            var result = new List<Guid>();
            for (var i = 0; i < count; i++)
            {
                var item = (byte*)list + ListHeader + i * ItemSize;
                if (*(int*)(item + StateOffset) == Wlanapi.StateConnected) result.Add(*(Guid*)item);
            }
            return result;
        }
        finally { Wlanapi.WlanFreeMemory(list); }
    }

    public bool? GetBool(Guid itf, WlanOpcode op)
    {
        var rc = Wlanapi.WlanQueryInterface(_handle, itf, (uint)op, 0, out var size, out var data, out _);
        if (rc != 0 || data == 0) return null;
        try { return size >= sizeof(int) ? *(int*)data != 0 : null; }
        finally { Wlanapi.WlanFreeMemory(data); }
    }

    public bool SetBool(Guid itf, WlanOpcode op, bool value)
    {
        int v = value ? 1 : 0;
        return Wlanapi.WlanSetInterface(_handle, itf, (uint)op, sizeof(int), &v, 0) == 0;
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0) Wlanapi.WlanCloseHandle(h, 0);
    }
}
