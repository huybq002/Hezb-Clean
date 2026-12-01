using System.Runtime.InteropServices;

namespace HezbClean.Booster.Platform.Audio;

/// <summary>
/// Processes that are using audio right now (Windows Core Audio sessions): something is
/// playing on an output device, or a microphone is open (voice chat, streaming). Boost must
/// not slow these down: a deprioritized Discord, Zalo call or OBS crackles or drops frames.
/// Read-only, no handle to any process is opened. Never throws; returns an empty set when
/// the audio service is unavailable.
/// </summary>
public static class AudioSessions
{
    private const int DeviceStateActive = 0x1;
    private const int EAll = 2;          // render and capture
    private const int ERender = 0;
    private const int SessionStateActive = 1;
    private const int SessionStateExpired = 2;
    private const int ClsCtxAll = 0x17;

    public static IReadOnlySet<int> ActivePids()
    {
        var pids = new HashSet<int>();
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            try
            {
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(EAll, DeviceStateActive, out var devices));
                Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
                for (var i = 0; i < count; i++)
                {
                    if (devices.Item(i, out var device) != 0 || device is null)
                    {
                        continue;
                    }

                    try
                    {
                        AddSessions(device, pids);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }

                Marshal.ReleaseComObject(devices);
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
            // no audio service / COM failure: protect nothing extra rather than fail the boost
        }

        pids.Remove(0); // the system sounds session
        return pids;
    }

    private static void AddSessions(IMMDevice device, HashSet<int> pids)
    {
        var flow = ERender;
        if (device is IMMEndpoint endpoint && endpoint.GetDataFlow(out var dataFlow) == 0)
        {
            flow = dataFlow;
        }

        var iid = typeof(IAudioSessionManager2).GUID;
        if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var managerObject) != 0 || managerObject is not IAudioSessionManager2 manager)
        {
            return;
        }

        try
        {
            if (manager.GetSessionEnumerator(out var sessions) != 0 || sessions is null)
            {
                return;
            }

            try
            {
                sessions.GetCount(out var count);
                for (var i = 0; i < count; i++)
                {
                    if (sessions.GetSession(i, out var control) != 0 || control is null)
                    {
                        continue;
                    }

                    try
                    {
                        if (control is not IAudioSessionControl2 control2 ||
                            control2.GetState(out var state) != 0 ||
                            control2.GetProcessId(out var pid) != 0)
                        {
                            continue;
                        }

                        // Output: only sessions playing now (a browser that played once keeps an
                        // inactive session). Microphone: an open session is a live call, even silent.
                        var live = flow == ERender ? state == SessionStateActive : state != SessionStateExpired;
                        if (live)
                        {
                            pids.Add((int)pid);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(control);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(sessions);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMEndpoint
    {
        [PreserveSig] int GetDataFlow(out int dataFlow);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr groupingParam, int flags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr groupingParam, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(IntPtr groupingParam, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);

        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }
}
