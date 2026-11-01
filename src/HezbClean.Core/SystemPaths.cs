using System.IO;

namespace HezbClean.Core;

/// <summary>
/// Well-known Windows system paths, resolved at runtime from the real system
/// drive instead of hard-coded "C:\" literals. The system drive is the drive
/// that hosts the Windows folder (falling back to the %SystemDrive%
/// environment variable, and finally to "C:" only if neither is available).
/// </summary>
public static class SystemPaths
{
    /// <summary>System drive root, with trailing separator — e.g. "C:\".</summary>
    public static string SystemDrive { get; } = ResolveSystemDrive();

    public static string WinReAgent => Path.Combine(SystemDrive, "$WinREAgent");
    public static string SysReset => Path.Combine(SystemDrive, "$SysReset");
    public static string HibernationFile => Path.Combine(SystemDrive, "hiberfil.sys");

    /// <summary>
    /// True while hibernation is enabled — the only state in which turning it
    /// off actually reclaims hiberfil.sys. When Windows already keeps the file
    /// for another reason (e.g. a running hypervisor), it is not reclaimable.
    /// </summary>
    public static bool HibernationEnabled
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Power");
                return key?.GetValue("HibernateEnabled") is not int value || value != 0;
            }
            catch
            {
                return true;
            }
        }
    }

    private static string ResolveSystemDrive()
    {
        var windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsFolder))
        {
            var root = Path.GetPathRoot(windowsFolder);
            if (!string.IsNullOrWhiteSpace(root))
            {
                return root;
            }
        }

        var systemDrive = Environment.GetEnvironmentVariable("SystemDrive");
        if (!string.IsNullOrWhiteSpace(systemDrive))
        {
            return systemDrive.TrimEnd('\\') + "\\";
        }

        return "C:\\";
    }
}
