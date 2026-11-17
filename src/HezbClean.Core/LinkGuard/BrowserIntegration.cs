using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HezbClean.Core.LinkGuard;

/// <param name="Key">StartMenuInternet subkey name, stable identifier (e.g. "Google Chrome").</param>
public sealed record BrowserInfo(string Key, string Name, string ExePath);

/// <summary>
/// Registers HezbClean as a selectable web browser for the current user and
/// forwards checked links to the real browser. Windows does not let apps make
/// themselves the default: the user picks HezbClean in Settings → Default apps.
/// Everything lives under HKCU, so no administrator rights are needed.
/// </summary>
public static class BrowserIntegration
{
    public const string ClientKey = "HezbClean";
    public const string ProgId = "HezbCleanURL";
    public const string OpenUrlArgument = "--open-url";

    /// <summary>Lightweight (non-WPF) exe that Windows starts for every clicked link.</summary>
    public const string LauncherFileName = "HezbClean.Link.exe";

    private const string ClientsPath = @"Software\Clients\StartMenuInternet";
    private const string CapabilitiesPath = ClientsPath + @"\" + ClientKey + @"\Capabilities";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(CapabilitiesPath);
        return key is not null;
    }

    /// <summary>True when Windows sends https links to HezbClean.</summary>
    public static bool IsDefaultBrowser() => CurrentDefaultProgId("https") == ProgId;

    /// <summary>The launcher next to the app exe, or null when it is missing (e.g. a dev build).</summary>
    public static string? LauncherPathFor(string appExe)
    {
        var directory = Path.GetDirectoryName(appExe);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var path = Path.Combine(directory, LauncherFileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Command Windows runs for a clicked link: the fast launcher when present,
    /// else the full app in --open-url mode.
    /// </summary>
    public static string UrlCommandFor(string appExe)
        => LauncherPathFor(appExe) is { } launcher
            ? $"\"{launcher}\" \"%1\""
            : $"\"{appExe}\" {OpenUrlArgument} \"%1\"";

    /// <summary>True when the registered link command already points at the current install.</summary>
    public static bool IsRegistrationCurrent(string appExe)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
        return key?.GetValue(string.Empty) as string == UrlCommandFor(appExe);
    }

    /// <summary>
    /// Re-points an existing registration at this install (moved folder, upgrade
    /// from a build without the launcher). Does nothing when never enabled.
    /// </summary>
    public static void EnsureCurrent(string appExe)
    {
        if (IsRegistered() && !IsRegistrationCurrent(appExe))
        {
            Register(appExe);
        }
    }

    public static void Register(string exePath)
    {
        var icon = $"\"{exePath}\",0";
        var openCommand = UrlCommandFor(exePath);

        using (var progId = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progId.SetValue(string.Empty, "Hezb Cleaner Link Guard");
            progId.SetValue("FriendlyTypeName", "Hezb Cleaner Link Guard");
            using var progIcon = progId.CreateSubKey("DefaultIcon");
            progIcon.SetValue(string.Empty, icon);
            using var command = progId.CreateSubKey(@"shell\open\command");
            command.SetValue(string.Empty, openCommand);
        }

        using (var client = Registry.CurrentUser.CreateSubKey($@"{ClientsPath}\{ClientKey}"))
        {
            client.SetValue(string.Empty, "Hezb Cleaner Link Guard");
            using (var clientIcon = client.CreateSubKey("DefaultIcon"))
            {
                clientIcon.SetValue(string.Empty, icon);
            }

            using (var command = client.CreateSubKey(@"shell\open\command"))
            {
                command.SetValue(string.Empty, $"\"{exePath}\"");
            }

            using var capabilities = client.CreateSubKey("Capabilities");
            capabilities.SetValue("ApplicationName", "Hezb Cleaner Link Guard");
            capabilities.SetValue("ApplicationDescription", "Checks links for phishing and malware before opening them in your browser.");
            capabilities.SetValue("ApplicationIcon", icon);
            using (var urls = capabilities.CreateSubKey("URLAssociations"))
            {
                urls.SetValue("http", ProgId);
                urls.SetValue("https", ProgId);
            }

            using var startMenu = capabilities.CreateSubKey("StartMenu");
            startMenu.SetValue("StartMenuInternet", ClientKey);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
        {
            registered.SetValue(ClientKey, CapabilitiesPath);
        }

        NotifyAssociationsChanged();
    }

    public static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"{ClientsPath}\{ClientKey}", throwOnMissingSubKey: false);
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
        {
            registered?.DeleteValue(ClientKey, throwOnMissingValue: false);
        }

        NotifyAssociationsChanged();
    }

    /// <summary>Opens Settings → Default apps on HezbClean's page (Windows 11), or the general page.</summary>
    public static void OpenDefaultAppsSettings()
    {
        foreach (var uri in new[] { $"ms-settings:defaultapps?registeredAppUser={ClientKey}", "ms-settings:defaultapps" })
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return;
            }
            catch
            {
                // try the next form
            }
        }
    }

    /// <summary>Reads one StartMenuInternet entry; null when it has no existing executable.</summary>
    private static BrowserInfo? ReadBrowser(RegistryKey clients, string name)
    {
        using var client = clients.OpenSubKey(name);
        using var command = client?.OpenSubKey(@"shell\open\command");
        var exe = command?.GetValue(string.Empty) is string line ? CommandLine.TryExtractExecutable(line) : null;
        if (exe is null || !File.Exists(exe))
        {
            return null;
        }

        var display = client?.GetValue(string.Empty) as string;
        return new BrowserInfo(name, string.IsNullOrWhiteSpace(display) ? name : display, exe);
    }

    /// <summary>Installed browsers (HKCU and HKLM), excluding HezbClean itself.</summary>
    public static IReadOnlyList<BrowserInfo> InstalledBrowsers()
    {
        var browsers = new Dictionary<string, BrowserInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var clients = root.OpenSubKey(ClientsPath);
                if (clients is null)
                {
                    continue;
                }

                foreach (var name in clients.GetSubKeyNames())
                {
                    if (name.Equals(ClientKey, StringComparison.OrdinalIgnoreCase) || browsers.ContainsKey(name))
                    {
                        continue;
                    }

                    if (ReadBrowser(clients, name) is { } browser)
                    {
                        browsers[name] = browser;
                    }
                }
            }
            catch
            {
                // unreadable registry branch: skip
            }
        }

        return browsers.Values.OrderBy(browser => browser.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The browser Windows currently uses for https, when it is not HezbClean.
    /// Captured before the user switches so links keep opening where they used to.
    /// </summary>
    public static BrowserInfo? CurrentDefaultBrowser()
    {
        var progId = CurrentDefaultProgId("https");
        if (progId is null || progId == ProgId)
        {
            return null;
        }

        foreach (var browser in InstalledBrowsers())
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var urls = root.OpenSubKey($@"{ClientsPath}\{browser.Key}\Capabilities\URLAssociations");
                if (urls?.GetValue("https") is string browserProgId &&
                    browserProgId.Equals(progId, StringComparison.OrdinalIgnoreCase))
                {
                    return browser;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Picks the browser to forward to: the configured one, else Microsoft Edge,
    /// else the first installed browser.
    /// </summary>
    public static BrowserInfo? ResolveForwardBrowser(string? configuredKey)
    {
        // Fast path for every link click: read only the configured browser's
        // registry key instead of enumerating all installed browsers.
        if (!string.IsNullOrWhiteSpace(configuredKey) &&
            !configuredKey.Equals(ClientKey, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var clients = root.OpenSubKey(ClientsPath);
                    if (clients is not null && ReadBrowser(clients, configuredKey) is { } configured)
                    {
                        return configured;
                    }
                }
                catch
                {
                    // unreadable registry branch: try the next one
                }
            }
        }

        var browsers = InstalledBrowsers();
        return browsers.FirstOrDefault(browser => browser.Key.Equals(configuredKey, StringComparison.OrdinalIgnoreCase))
               ?? browsers.FirstOrDefault(browser => browser.Name.Contains("Edge", StringComparison.OrdinalIgnoreCase))
               ?? browsers.FirstOrDefault();
    }

    /// <summary>Opens an http(s) URL in the given browser. The URL is passed as one argument.</summary>
    public static bool Launch(BrowserInfo browser, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        try
        {
            var start = new ProcessStartInfo(browser.ExePath) { UseShellExecute = false };
            start.ArgumentList.Add(uri.AbsoluteUri);
            using var process = Process.Start(start);
            return process is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string? CurrentDefaultProgId(string scheme)
    {
        // Newer Windows 11 builds keep the choice under UserChoiceLatest.
        foreach (var leaf in new[] { "UserChoiceLatest", "UserChoice" })
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    $@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{scheme}\{leaf}");
                if (key?.GetValue("ProgId") is string progId && !string.IsNullOrWhiteSpace(progId))
                {
                    return progId;
                }
            }
            catch
            {
                // fall through
            }
        }

        return null;
    }

    private static void NotifyAssociationsChanged()
    {
        const int ShcneAssocChanged = 0x08000000;
        try
        {
            SHChangeNotify(ShcneAssocChanged, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // cosmetic: Settings picks the change up on next open anyway
        }
    }
}
