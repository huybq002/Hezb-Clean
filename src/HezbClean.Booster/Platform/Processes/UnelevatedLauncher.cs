using System.Diagnostics;
using System.Security.Principal;

namespace HezbClean.Booster.Platform.Processes;

/// <summary>
/// Starts programs as the normal user even when Hezb Cleaner itself runs as administrator
/// ("Restart as admin" for the admin-only tweaks). Without this, apps Boost closed and
/// reopens (OneDrive, Teams...) and a restarted Explorer would come back with full admin
/// rights. When elevated, the start is handed to the running Explorer, which launches it
/// with the user's own token.
/// </summary>
public static class UnelevatedLauncher
{
    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Starts <paramref name="path"/>. Elevated: the arguments cannot be passed through Explorer
    /// and are dropped (apps then open in their normal mode). Returns false on failure.
    /// </summary>
    public static bool Start(string path, string arguments, string? workingDirectory = null)
    {
        try
        {
            if (!IsElevated)
            {
                using var process = Process.Start(new ProcessStartInfo(path)
                {
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(path) ?? string.Empty,
                    UseShellExecute = true,
                });
                return true;
            }

            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                return false; // nobody to hand the start to; never start it as admin
            }

            using var handoff = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                $"\"{path}\"")
            {
                UseShellExecute = false,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Brings Explorer back after it was ended. Windows restarts the shell by itself; only if it
    /// did not, start it, with a basic-user token when this process is elevated.
    /// </summary>
    public static void EnsureExplorer(TimeSpan waitForWindows)
    {
        var deadline = DateTime.UtcNow + waitForWindows;
        while (DateTime.UtcNow < deadline)
        {
            if (Process.GetProcessesByName("explorer").Length > 0)
            {
                return;
            }

            Thread.Sleep(250);
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var explorer = Path.Combine(windows, "explorer.exe");
        try
        {
            using var process = IsElevated
                ? Process.Start(new ProcessStartInfo(Path.Combine(windows, "System32", "runas.exe"),
                    $"/trustlevel:0x20000 \"{explorer}\"") { UseShellExecute = false, CreateNoWindow = true })
                : Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true });
        }
        catch
        {
            // the user can start it from Task Manager
        }
    }
}
