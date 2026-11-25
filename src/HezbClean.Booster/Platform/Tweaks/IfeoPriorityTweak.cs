using System.Security.Cryptography;
using System.Text;
using HezbClean.Booster.Core.Configuration;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Core.Tweaks;
using Microsoft.Win32;

namespace HezbClean.Booster.Platform.Tweaks;

/// <summary>
/// B2: persistent CPU priority for one game via Image File Execution Options.
/// Layout (Windows "UseFilter" mechanism, so two games with the same exe name in different folders
/// do not collide):
/// <code>
/// HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\&lt;exe file name&gt;
///     UseFilter                    DWORD 1
///     HezbBoosterCreatedUseFilter  DWORD 1   (ours: marker, only when WE created UseFilter)
///     HezbBooster_&lt;8 hex of SHA-256(normalized full path)&gt;      (one filter subkey per game)
///         FilterFullPath           REG_SZ  full path of the exe
///         PerfOptions
///             CpuPriorityClass     DWORD 3  (High)
/// </code>
/// With UseFilter set, Windows scans the subkeys of the exe key for a matching FilterFullPath and
/// applies that subkey's own PerfOptions, so PerfOptions lives under the filter subkey, not the exe key.
/// Remove deletes only our subkey, never a foreign subkey or value.
/// </summary>
public sealed class IfeoPriorityTweak : IGameTweak
{
    public const string DefaultIfeoPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string SubKeyPrefix = "HezbBooster_";
    private const string UseFilterValue = "UseFilter";
    private const string CreatedMarker = "HezbBoosterCreatedUseFilter";
    private const string PrevMarker = "HezbBoosterPrevUseFilter";
    private const string FilterFullPathValue = "FilterFullPath";
    private const string PerfOptionsKey = "PerfOptions";
    private const string CpuPriorityValue = "CpuPriorityClass";
    /// <summary>CpuPriorityClass 3 = High. Never 4 (Realtime).</summary>
    private const int CpuPriorityHigh = 3;

    private readonly RegistryKey _root;
    private readonly string _ifeoPath;

    public IfeoPriorityTweak() : this(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), DefaultIfeoPath) { }

    /// <summary>Test seam: IFEO-shaped tree under another root (the root is not disposed here).</summary>
    internal IfeoPriorityTweak(RegistryKey root, string ifeoPath) { _root = root; _ifeoPath = ifeoPath; }

    public TweakInfo Info { get; } = new("boost.priority", TweakCategory.Boost, TweakScope.Persistent, RiskLevel.Medium, false);

    /// <summary>Exe file name for the IFEO key; throws ArgumentException for anything that is not a plain, fully qualified exe path.</summary>
    internal static string ExeFileName(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("Exe path is empty", nameof(exePath));
        if (exePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(exePath))
            throw new ArgumentException("Exe path must be a valid fully qualified path", nameof(exePath));
        var name = Path.GetFileName(exePath);
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('\\') || name.Contains('/'))
            throw new ArgumentException("Exe file name is invalid", nameof(exePath));
        return name;
    }

    internal static string SubKeyName(string exePath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(PathNormalizer.Normalize(exePath)));
        return SubKeyPrefix + Convert.ToHexString(hash).ToLowerInvariant()[..8];
    }

    public Task ApplyForGameAsync(GameEntry game, CancellationToken ct)
    {
        var exe = ExeFileName(game.ExePath);   // validate before touching the registry
        var sub = SubKeyName(game.ExePath);
        using var exeKey = _root.CreateSubKey(_ifeoPath + "\\" + exe, true);
        // Ownership markers are written BEFORE UseFilter changes, so a crash in between never leaves
        // an unowned change. A foreign UseFilter != 1 (e.g. 0) is recorded in HezbBoosterPrevUseFilter
        // and put back when our last subkey is removed.
        var current = exeKey.GetValue(UseFilterValue);
        if (current is null)
        {
            if (exeKey.GetValue(CreatedMarker) is null && exeKey.GetValue(PrevMarker) is null)
                exeKey.SetValue(CreatedMarker, 1, RegistryValueKind.DWord);
            exeKey.SetValue(UseFilterValue, 1, RegistryValueKind.DWord);
        }
        else if (current is not 1)
        {
            if (current is not int prev)
                throw new InvalidOperationException("UseFilter has a non-DWORD value; refusing to overwrite it");
            if (exeKey.GetValue(PrevMarker) is null && exeKey.GetValue(CreatedMarker) is null)
                exeKey.SetValue(PrevMarker, prev, RegistryValueKind.DWord);
            exeKey.SetValue(UseFilterValue, 1, RegistryValueKind.DWord);
        }
        using var filter = exeKey.CreateSubKey(sub, true);
        filter.SetValue(FilterFullPathValue, Path.GetFullPath(game.ExePath), RegistryValueKind.String);
        using var perf = filter.CreateSubKey(PerfOptionsKey, true);
        perf.SetValue(CpuPriorityValue, CpuPriorityHigh, RegistryValueKind.DWord);
        return Task.CompletedTask;
    }

    public Task RemoveForGameAsync(GameEntry game, CancellationToken ct)
    {
        var exe = ExeFileName(game.ExePath);
        var sub = SubKeyName(game.ExePath);
        var exePath = _ifeoPath + "\\" + exe;
        using (var exeKey = _root.OpenSubKey(exePath, true))
        {
            if (exeKey is null) return Task.CompletedTask;
            exeKey.DeleteSubKeyTree(sub, false);
            if (exeKey.SubKeyCount == 0)
            {
                if (exeKey.GetValue(CreatedMarker) is 1)
                {
                    exeKey.DeleteValue(UseFilterValue, false);
                    exeKey.DeleteValue(CreatedMarker, false);
                }
                else if (exeKey.GetValue(PrevMarker) is int prev)
                {
                    exeKey.SetValue(UseFilterValue, prev, RegistryValueKind.DWord);
                    exeKey.DeleteValue(PrevMarker, false);
                }
            }
        }
        // Delete the exe key only if nothing at all (foreign values included) is left.
        using (var again = _root.OpenSubKey(exePath, false))
        {
            if (again is null || again.SubKeyCount != 0 || again.ValueCount != 0) return Task.CompletedTask;
        }
        _root.DeleteSubKey(exePath, false);
        return Task.CompletedTask;
    }
}
