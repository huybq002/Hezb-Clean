using Microsoft.Win32;

namespace HezbClean.Core.Cleanup;

/// <summary>
/// Unattended Disk Cleanup. cleanmgr's "/sagerun:N" cleans the handlers whose
/// "StateFlagsNNNN" value is 2 and shows no dialog that waits for a click (unlike
/// "/verylowdisk", which ends on a summary box). The helper writes the selection
/// just before the run and removes it afterwards.
/// </summary>
public static class DiskCleanupPreset
{
    public const int SageRunId = 742;
    public const string ValueName = "StateFlags0742";
    public const string HandlersKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";

    /// <summary>
    /// Handlers that only remove caches, logs and leftovers. Left out on purpose: the user's
    /// Downloads folder and Recycle Bin, Windows.old ("Previous Installations", the rollback),
    /// reset images (ESD), File History versions, language packs and the search index.
    /// </summary>
    public static readonly IReadOnlySet<string> SafeHandlers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Active Setup Temp Folders",
        "D3D Shader Cache",
        "Delivery Optimization Files",
        "Device Driver Packages",
        "Diagnostic Data Viewer database files",
        "Downloaded Program Files",
        "Feedback Hub Archive log files",
        "Internet Cache Files",
        "Offline Pages Files",
        "Old ChkDsk Files",
        "RetailDemo Offline Content",
        "Setup Log Files",
        "System error memory dump files",
        "System error minidump files",
        "Temporary Files",
        "Temporary Setup Files",
        "Temporary Sync Files",
        "Thumbnail Cache",
        "Update Cleanup",
        "Upgrade Discarded Files",
        "Windows Defender",
        "Windows Error Reporting Files",
        "Windows Reset Log Files",
        "Windows Upgrade Log Files"
    };

    public static string Arguments => $"/sagerun:{SageRunId}";

    /// <summary>Selects the safe handlers present on this PC (needs admin). Returns their names.</summary>
    public static IReadOnlyList<string> Apply()
    {
        var selected = new List<string>();
        using var handlers = Registry.LocalMachine.OpenSubKey(HandlersKey);
        if (handlers is null)
        {
            return selected;
        }

        foreach (var name in handlers.GetSubKeyNames())
        {
            using var handler = handlers.OpenSubKey(name, writable: true);
            if (handler is null)
            {
                continue;
            }

            if (SafeHandlers.Contains(name))
            {
                handler.SetValue(ValueName, 2, RegistryValueKind.DWord);
                selected.Add(name);
            }
            else if (handler.GetValue(ValueName) is not null)
            {
                handler.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }

        return selected;
    }

    /// <summary>Removes the selection again; best effort.</summary>
    public static void Clear()
    {
        try
        {
            using var handlers = Registry.LocalMachine.OpenSubKey(HandlersKey);
            if (handlers is null)
            {
                return;
            }

            foreach (var name in handlers.GetSubKeyNames())
            {
                try
                {
                    using var handler = handlers.OpenSubKey(name, writable: true);
                    handler?.DeleteValue(ValueName, throwOnMissingValue: false);
                }
                catch
                {
                    // a handler key we cannot write
                }
            }
        }
        catch
        {
            // registry unavailable
        }
    }
}
