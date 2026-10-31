using System.Diagnostics;
using System.IO;
using System.Text.Json;
using HezbClean.Core.Models;
using HezbClean.Core.Scanning;
using Microsoft.Win32;

namespace HezbClean.Core.Apps;

public static class AppInventory
{
    public static async Task<ScanCategory?> DetectAppsCategory(CancellationToken cancellationToken)
    {
        var items = new List<ScanItem>();

        try
        {
            items.AddRange(await DetectStoreAppsAsync(cancellationToken).ConfigureAwait(false));
        }
        catch
        {
            // app inventory must never break a scan
        }

        try
        {
            items.AddRange(DetectWin32Apps());
        }
        catch
        {
            // registry inventory must never break a scan
        }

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

        foreach (var element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = GetString(element, "Name");
            var packageFullName = GetString(element, "PackageFullName");
            var installLocation = GetString(element, "InstallLocation");

            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(packageFullName) ||
                string.IsNullOrWhiteSpace(installLocation) ||
                !installLocation.StartsWith(packagesRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var measurement = await Task.Run(
                () => FastScanner.Measure(installLocation, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            if (measurement.Bytes <= 0)
            {
                continue;
            }

            list.Add(new ScanItem(
                name,
                installLocation,
                measurement.Bytes,
                new[] { "store:" + packageFullName }));
        }

        return list;
    }

    private static List<ScanItem> DetectWin32Apps()
    {
        var list = new List<ScanItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var hive in new[] { Registry.CurrentUser })
        {
            using var root = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root is null)
            {
                continue;
            }

            foreach (var subKeyName in root.GetSubKeyNames())
            {
                using var subKey = root.OpenSubKey(subKeyName);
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

                var blockedFragments = new[]
                {
                    "runtime", "sdk", "driver", "visual c++", ".net", "sql server",
                    "windows subsystem", "onedrive", "defender", "webview2", "edge",
                    "service pack", "update for ", "teams machine-wide"
                };

                if (blockedFragments.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var sizeKb = subKey.GetValue("EstimatedSize") as int? ?? 0;
                if (sizeKb <= 0 || !seen.Add(name))
                {
                    continue;
                }

                var location = subKey.GetValue("InstallLocation") as string ?? string.Empty;

                list.Add(new ScanItem(
                    name,
                    location,
                    (long)sizeKb * 1024,
                    new[] { "win32:" + command }));
            }
        }

        return list;
    }

    private static async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = $"-NoProfile -NonInteractive -Command \"{script}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        while (!process.WaitForExit(1000))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        await stderrTask.ConfigureAwait(false);
        return (await stdoutTask.ConfigureAwait(false)).Trim();
    }

    private static string GetString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }
}
