using System.IO;
using System.Text.Json;
using HezbClean.Core.Models;
using HezbClean.Core.Scanning;
using Microsoft.Win32;

namespace HezbClean.Core.Apps;

public static class AppInventory
{
    // Win32 (registry ARP) entries that are Windows components, runtimes, drivers or
    // infrastructure — never offered for uninstall. User applications are kept visible.
    private static readonly string[] SystemAppBlockedFragments =
    {
        "windows subsystem", "windows application compatibility", "iis express",
        "application compatibility fix", "sql server", "visual c++", "c++ redistributable",
        ".net", "dotnet", "asp.net", "windows desktop runtime", "windows app runtime",
        "windowsappruntime", "odbc driver", "openal", "defender", "security update",
        "hotfix", "service pack", "update for ", "teams machine-wide", "webview2", "edge",
        "runtime", "sdk", "driver", "management engine", "me wmi", "fingerprint",
        "qualcomm", "hardware accelerated", "intel(r) ", "goodix", "apphost", "host fx",
        "toolset", "shared management", "database engine", "localdb", "connection info",
        "dmf", "common files", "diagnostics", "targeting pack", "manifest", "workload",
        "mono toolchain", "xamarin", "rsfx driver", "setup bootstrap", "setup arp",
        "sql2022", "analysis services", "integration services", "web deploy", "ssms",
        "isolated shell", "visual studio tools", "hosting support", "coreeditorfonts",
        "iis ", "update health", "card reader", "integrated sensor",
        "supportassist", "optane", "subsystemforlinux", "meeting add-in",
        "extensibility component", "help viewer", "dynamic application loader",
        "standard library", "test suite", "tcl/tk", "documentation",
        "core interpreter", "development libraries", "utility scripts",
        "pip bootstrap", "add to path", "executables", "python launcher",
        "actionserver", "actions server", "pushnotificationutility",
        "shellextension", "shell extension"
    };

    // Store (Appx) packages that are frameworks, codecs, OEM/driver components or
    // Windows shell infrastructure — never offered for uninstall.
    private static readonly string[] SystemStoreBlockedFragments =
    {
        "microsoft.net", "microsoft.ui.xaml", "microsoft.windowsappruntime",
        "windowsappruntime", "microsoft.vclibs", "microsoft.services.wegb",
        "runtime", "framework", "sdk", "vp9video", "hevcvideo", "mpeg2video",
        "webpimage", "webmedia", "desktopappinstaller", "winget", "storeexperience",
        "windowsstore", "sechealthui", "appresolverux", "filepicker", "capturepicker",
        "creddialoghost", "bioenrollment", "contentdeliverymanager", "printdialog",
        "xbox", "gameoverlay", "speechtotext", "tcui", "windowscommunicationsapps",
        "windowsmaps", "immersivecontrolpanel", "onedrive", "thunderbolt",
        "intelgraphics", "wavesaudio", "maxxaudio", "dell", "dellsupportassist",
        "supportassist", "applicationcompatibility", "advertising", "languageexperience",
        "windows subsystem", "systemapps", "edge", "heifimageextension",
        "avcencoder", "av1video", "rawimageextension", "webexperience",
        "startexperiencesapp", "storepurchaseapp", "mixedreality", "gethelp",
        "subsystemforlinux", "optane", "crossdevice", "virtualprinter",
        "actionsserver", "pushnotificationutility", "shellextension",
        "visualstudiocode"
    };

    public static async Task<ScanCategory?> DetectAppsCategory(CancellationToken cancellationToken)
    {
        // Store (PowerShell) and Win32 (registry + disk) inventories are
        // independent: run them concurrently. Each must never break a scan.
        var storeTask = SafeDetectAsync(() => DetectStoreAppsAsync(cancellationToken));
        var win32Task = SafeDetectAsync(() => DetectWin32AppsAsync(cancellationToken));
        await Task.WhenAll(storeTask, win32Task).ConfigureAwait(false);

        var items = new List<ScanItem>(storeTask.Result.Count + win32Task.Result.Count);
        items.AddRange(storeTask.Result);
        items.AddRange(win32Task.Result);

        if (items.Count == 0)
        {
            return null;
        }

        items = items.OrderByDescending(item => item.SizeBytes).ToList();

        return new ScanCategory(
            "apps",
            "Cat.Apps.Name",
            "Cat.Apps.Desc",
            items.Sum(item => item.SizeBytes),
            items.Count,
            SafetyLevel.Caution,
            false,
            items[0].Path,
            items);
    }

    private static async Task<List<ScanItem>> SafeDetectAsync(Func<Task<List<ScanItem>>> detect)
    {
        try
        {
            return await Task.Run(detect).ConfigureAwait(false);
        }
        catch
        {
            return new List<ScanItem>();
        }
    }

    private static async Task<List<ScanItem>> DetectStoreAppsAsync(CancellationToken cancellationToken)
    {
        var list = new List<ScanItem>();
        var json = await RunPowerShellAsync(
            "Get-AppxPackage | Select-Object Name, PackageFullName, InstallLocation | ConvertTo-Json -Compress",
            cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(json))
        {
            return list;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var elements = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray().ToArray()
            : new[] { root };

        var packagesRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages");

        var candidates = new List<(string Name, string PackageFullName, string InstallLocation)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = GetString(element, "Name");
            var packageFullName = GetString(element, "PackageFullName");
            var installLocation = GetString(element, "InstallLocation");

            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(packageFullName) ||
                string.IsNullOrWhiteSpace(installLocation))
            {
                continue;
            }

            if (SystemStoreBlockedFragments.Any(fragment =>
                    name.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (installLocation.StartsWith(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // User packages live either under %LOCALAPPDATA%\Packages (legacy)
            // or <ProgramFiles>\WindowsApps (modern Windows). Anything else is
            // not a per-user application we should offer for removal.
            var windowsAppsRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "WindowsApps");
            if (!installLocation.StartsWith(packagesRoot, StringComparison.OrdinalIgnoreCase) &&
                !installLocation.StartsWith(windowsAppsRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seen.Add(name))
            {
                continue;
            }

            candidates.Add((name, packageFullName, installLocation));
        }

        if (candidates.Count == 0)
        {
            return list;
        }

        // Each index is written by exactly one worker: no lock needed.
        var measurements = new long[candidates.Count];
        await FastScanner.MeasureAllAsync(
            Enumerable.Range(0, candidates.Count),
            4,
            (index, token) => FastScanner.Measure(candidates[index].InstallLocation, token),
            (index, measurement) => measurements[index] = measurement.Bytes,
            cancellationToken).ConfigureAwait(false);

        for (var index = 0; index < candidates.Count; index++)
        {
            if (measurements[index] <= 0)
            {
                continue;
            }

            list.Add(new ScanItem(
                candidates[index].Name,
                candidates[index].InstallLocation,
                measurements[index],
                new[] { "store:" + candidates[index].PackageFullName }));
        }

        return list;
    }

    private static async Task<List<ScanItem>> DetectWin32AppsAsync(CancellationToken cancellationToken)
    {
        var hives = new (RegistryKey BaseKey, string SubKey)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };

        var candidates = new List<(string Name, string Command, string Location, long SizeBytes)>();

        foreach (var (baseKey, subKeyName) in hives)
        {
            using var root = baseKey.OpenSubKey(subKeyName);
            if (root is null)
            {
                continue;
            }

            foreach (var subKeyNameEntry in root.GetSubKeyNames())
            {
                using var subKey = root.OpenSubKey(subKeyNameEntry);
                if (subKey is null)
                {
                    continue;
                }

                var name = subKey.GetValue("DisplayName") as string;
                var command = subKey.GetValue("QuietUninstallString") as string
                              ?? subKey.GetValue("UninstallString") as string;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command))
                {
                    continue;
                }

                if (name.StartsWith("Update for ", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Hotfix", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Security Update", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (SystemAppBlockedFragments.Any(fragment =>
                        name.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                long sizeBytes = 0;
                if (subKey.GetValue("EstimatedSize") is int sizeKb && sizeKb > 0)
                {
                    sizeBytes = (long)sizeKb * 1024;
                }

                var location = subKey.GetValue("InstallLocation") as string ?? string.Empty;
                candidates.Add((name, command, location, sizeBytes));
            }
        }

        // Publishers often omit EstimatedSize (WinRAR, JetBrains IDEs, CapCut, OBS,
        // FFmpeg, EvoX, ...). Measure InstallLocation — or, failing that, the
        // uninstaller's own directory — so those apps are still visible. Apps
        // that already report EstimatedSize are not walked on disk.
        var measureJobs = new List<(int Index, string? Root)>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            var root = ResolveMeasureRoot(candidate.Location, candidate.Command);
            if (root is null)
            {
                continue;
            }

            if (candidate.SizeBytes > 0)
            {
                // Keep a usable path even when the registry omits InstallLocation.
                if (string.IsNullOrWhiteSpace(candidate.Location))
                {
                    candidate.Location = root;
                    candidates[index] = candidate;
                }

                continue;
            }

            measureJobs.Add((index, root));
        }

        if (measureJobs.Count > 0)
        {
            var sync = new object();
            await FastScanner.MeasureAllAsync(
                measureJobs,
                4,
                (job, token) => FastScanner.Measure(job.Root!, token),
                (job, measurement) =>
                {
                    lock (sync)
                    {
                        var updated = candidates[job.Index];
                        updated.SizeBytes = measurement.Bytes;
                        // Keep a usable path even when the registry omits
                        // InstallLocation: fall back to the measured root.
                        if (string.IsNullOrWhiteSpace(updated.Location))
                        {
                            updated.Location = job.Root!;
                        }

                        candidates[job.Index] = updated;
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }

        var byName = new Dictionary<string, (string Name, string Command, string Location, long SizeBytes)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            if (candidate.SizeBytes <= 0)
            {
                continue;
            }

            if (byName.TryGetValue(candidate.Name, out var existing))
            {
                var merged = existing;
                if (string.IsNullOrWhiteSpace(existing.Location) &&
                    !string.IsNullOrWhiteSpace(candidate.Location))
                {
                    merged.Location = candidate.Location;
                }

                if (existing.SizeBytes < candidate.SizeBytes)
                {
                    merged.SizeBytes = candidate.SizeBytes;
                }

                byName[candidate.Name] = merged;
                continue;
            }

            byName.Add(candidate.Name, candidate);
        }

        var list = new List<ScanItem>(byName.Count);
        foreach (var candidate in byName.Values)
        {
            list.Add(new ScanItem(
                candidate.Name,
                candidate.Location,
                candidate.SizeBytes,
                new[] { "win32:" + candidate.Command }));
        }

        return list;
    }

    private static string? ResolveMeasureRoot(string location, string command)
    {
        if (!string.IsNullOrWhiteSpace(location) && Directory.Exists(location))
        {
            return location;
        }

        var executable = CommandLine.TryExtractExecutable(command);
        if (executable is null)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(executable);
        return !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory)
            ? directory
            : null;
    }

    private static async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken)
    {
        // Read-only query: safe to kill when the scan is cancelled.
        var (_, stdout, _) = await ProcessTools.RunCapturedAsync(
                "powershell",
                $"-NoProfile -NonInteractive -Command \"{script}\"",
                cancellationToken,
                killOnCancel: true)
            .ConfigureAwait(false);
        return stdout.Trim();
    }

    private static string GetString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }
}
