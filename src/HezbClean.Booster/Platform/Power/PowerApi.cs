using System.ComponentModel;
using System.Runtime.InteropServices;
using HezbClean.Booster.Platform.Native;

namespace HezbClean.Booster.Platform.Power;

public static class PowerGuids
{
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    /// <summary>Fixed GUID of the High Performance clone owned by Hezb Booster.</summary>
    public static readonly Guid HezbHighPerformance = new("7b3c1e52-9f4a-4d8e-b1a6-5c2e0d94f8a3");
    public static readonly Guid OverlayBestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");
    public static readonly Guid OverlayBalanced = Guid.Empty;
    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid PerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid SubWireless = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
    public static readonly Guid WirelessPowerSaving = new("12bbebe6-58d6-4636-95bb-3217ef867c1a");
}

public sealed unsafe class PowerApi
{
    private static void Check(uint rc, string api)
    {
        if (rc != 0) throw new Win32Exception((int)rc, $"{api} failed ({rc})");
    }

    private static Guid TakeGuid(nint p)
    {
        try { return Marshal.PtrToStructure<Guid>(p); }
        finally { PowrProf.LocalFree(p); }
    }

    public Guid GetActiveScheme()
    {
        Check(PowrProf.PowerGetActiveScheme(0, out var p), nameof(PowrProf.PowerGetActiveScheme));
        return TakeGuid(p);
    }

    public void SetActiveScheme(Guid g) =>
        Check(PowrProf.PowerSetActiveScheme(0, in g), nameof(PowrProf.PowerSetActiveScheme));

    public IReadOnlyList<Guid> ListSchemes()
    {
        var list = new List<Guid>();
        for (uint i = 0; ; i++)
        {
            Guid g;
            uint size = (uint)sizeof(Guid);
            var rc = PowrProf.PowerEnumerate(0, null, null, PowrProf.AccessScheme, i, (byte*)&g, ref size);
            if (rc == PowrProf.ErrorNoMoreItems) break;
            Check(rc, nameof(PowrProf.PowerEnumerate));
            list.Add(g);
        }
        return list;
    }

    public Guid DuplicateScheme(Guid source)
    {
        nint p = 0;
        Check(PowrProf.PowerDuplicateScheme(0, in source, ref p), nameof(PowrProf.PowerDuplicateScheme));
        return TakeGuid(p);
    }

    /// <summary>Clones into a caller-chosen GUID (the API uses *dest as the new GUID when it is non-null).</summary>
    public void DuplicateSchemeTo(Guid source, Guid dest)
    {
        var p = Marshal.AllocHGlobal(sizeof(Guid));
        try
        {
            Marshal.StructureToPtr(dest, p, false);
            var q = p;
            Check(PowrProf.PowerDuplicateScheme(0, in source, ref q), nameof(PowrProf.PowerDuplicateScheme));
            if (q != p) { PowrProf.LocalFree(q); throw new InvalidOperationException("API ignored requested GUID"); }
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    public bool SchemeExists(Guid scheme)
    {
        try { ReadAc(scheme, PowerGuids.SubProcessor, PowerGuids.ProcThrottleMax); return true; }
        catch (Win32Exception) { return false; }
    }

    public void DeleteScheme(Guid scheme) =>
        Check(PowrProf.PowerDeleteScheme(0, in scheme), nameof(PowrProf.PowerDeleteScheme));

    public string? ReadFriendlyName(Guid scheme)
    {
        uint size = 512;
        while (true)
        {
            var buf = new byte[size];
            fixed (byte* b = buf)
            {
                var rc = PowrProf.PowerReadFriendlyName(0, in scheme, null, null, b, ref size);
                if (rc == PowrProf.ErrorMoreData) continue;
                if (rc != 0) return null;
                return Marshal.PtrToStringUni((nint)b);
            }
        }
    }

    public void WriteFriendlyName(Guid scheme, string name)
    {
        var bytes = System.Text.Encoding.Unicode.GetBytes(name + "\0");
        fixed (byte* b = bytes)
            Check(PowrProf.PowerWriteFriendlyName(0, in scheme, null, null, b, (uint)bytes.Length),
                nameof(PowrProf.PowerWriteFriendlyName));
    }

    /// <summary>Undocumented API: any failure (incl. missing entry point on Windows 10) returns false.</summary>
    public bool TryGetOverlay(out Guid g)
    {
        g = Guid.Empty;
        try
        {
            if (PowrProf.PowerGetEffectiveOverlayScheme(out var o) != 0) return false;
            g = o;
            return true;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    public bool TrySetOverlay(Guid g)
    {
        try { return PowrProf.PowerSetActiveOverlayScheme(g) == 0; }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    public uint ReadAc(Guid scheme, Guid sub, Guid setting)
    {
        Check(PowrProf.PowerReadACValueIndex(0, in scheme, in sub, in setting, out var v), "PowerReadACValueIndex");
        return v;
    }

    public uint ReadDc(Guid scheme, Guid sub, Guid setting)
    {
        Check(PowrProf.PowerReadDCValueIndex(0, in scheme, in sub, in setting, out var v), "PowerReadDCValueIndex");
        return v;
    }

    public void WriteAc(Guid scheme, Guid sub, Guid setting, uint v)
    {
        Check(PowrProf.PowerWriteACValueIndex(0, in scheme, in sub, in setting, v), "PowerWriteACValueIndex");
        ReactivateIfActive(scheme);
    }

    public void WriteDc(Guid scheme, Guid sub, Guid setting, uint v)
    {
        Check(PowrProf.PowerWriteDCValueIndex(0, in scheme, in sub, in setting, v), "PowerWriteDCValueIndex");
        ReactivateIfActive(scheme);
    }

    private void ReactivateIfActive(Guid scheme)
    {
        if (GetActiveScheme() == scheme) SetActiveScheme(scheme);
    }
}
