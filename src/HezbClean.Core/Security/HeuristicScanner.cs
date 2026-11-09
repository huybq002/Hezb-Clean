using System.IO;
using HezbClean.Core.Scanning;
using Microsoft.Win32;

namespace HezbClean.Core.Security;

public sealed record AutorunEntry(RegistryValueRef Location, string Command);

/// <summary>
/// Folders and registry sources the heuristic scan reads. <see cref="Default"/>
/// resolves them for the current user; tests pass their own.
/// </summary>
public sealed record HeuristicScanOptions(
    IReadOnlyList<string> SweepRoots,
    IReadOnlyList<string> StartupRoots,
    IReadOnlyList<string> AppDataRoots,
    IReadOnlyList<string> SuspiciousAutorunRoots,
    Func<IReadOnlyList<AutorunEntry>> ReadAutoruns,
    int MaxSweepDepth = 6)
{
    public static HeuristicScanOptions Default()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(profile, "Downloads");
        var temp = Path.GetTempPath();
        var windowsTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

        return new HeuristicScanOptions(
            Distinct(temp, downloads, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            Distinct(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)),
            Distinct(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            Distinct(temp, windowsTemp, downloads),
            HeuristicScanner.ReadRegistryAutoruns);
    }

    /// <summary>
    /// Options for one scan mode, derived from <paramref name="baseline"/> (the
    /// full-scan defaults):
    /// Quick keeps every persistence check but only sweeps the top two levels;
    /// Custom sweeps only the chosen folder and skips persistence checks.
    /// </summary>
    public static HeuristicScanOptions ForRequest(SecurityScanRequest request, HeuristicScanOptions baseline)
    {
        return request.Mode switch
        {
            SecurityScanMode.Quick => baseline with { MaxSweepDepth = 1 },
            SecurityScanMode.Custom => new HeuristicScanOptions(
                string.IsNullOrWhiteSpace(request.CustomPath) ? Array.Empty<string>() : new[] { request.CustomPath },
                Array.Empty<string>(),
                Array.Empty<string>(),
                baseline.SuspiciousAutorunRoots,
                () => Array.Empty<AutorunEntry>(),
                MaxSweepDepth: 12),
            _ => baseline
        };
    }

    private static IReadOnlyList<string> Distinct(params string[] paths)
        => paths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

/// <summary>
/// Read-only heuristic scan for persistence and disguised executables. It does
/// not replace an antivirus engine; Defender handles signature detection.
/// </summary>
public static class HeuristicScanner
{
    private static readonly (string Hive, RegistryKey Root, string SubKey)[] AutorunKeys =
    {
        ("HKCU", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        ("HKCU", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
        ("HKLM", Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM", Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
        ("HKLM", Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM", Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce")
    };

    /// <summary>Registry subkeys the elevated helper may delete values from.</summary>
    public static IReadOnlyList<string> AllowedAutorunSubKeys { get; } =
        AutorunKeys.Select(key => key.SubKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<ThreatItem> Scan(
        HeuristicScanOptions options,
        IProgress<SecurityProgress>? progress,
        CancellationToken cancellationToken)
    {
        var threats = new List<ThreatItem>();

        progress?.Report(new SecurityProgress("Sec.PhaseAutoruns", string.Empty));
        foreach (var entry in SafeRead(options.ReadAutoruns))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (EvaluateAutorun(entry, options, threats.Count) is { } threat)
            {
                threats.Add(threat);
            }
        }

        foreach (var root in options.StartupRoots)
        {
            SweepFiles(root, FileContext.Startup, maxDepth: 0, threats, progress, cancellationToken);
        }

        foreach (var root in options.AppDataRoots)
        {
            SweepFiles(root, FileContext.AppDataRoot, maxDepth: 0, threats, progress, cancellationToken);
        }

        foreach (var root in options.SweepRoots)
        {
            SweepFiles(root, FileContext.Sweep, options.MaxSweepDepth, threats, progress, cancellationToken);
        }

        return threats;
    }

    public static IReadOnlyList<AutorunEntry> ReadRegistryAutoruns()
    {
        var entries = new List<AutorunEntry>();
        foreach (var (hive, root, subKey) in AutorunKeys)
        {
            try
            {
                using var key = root.OpenSubKey(subKey);
                if (key is null)
                {
                    continue;
                }

                foreach (var valueName in key.GetValueNames())
                {
                    if (string.IsNullOrEmpty(valueName) || key.GetValue(valueName) is not string command)
                    {
                        continue;
                    }

                    entries.Add(new AutorunEntry(new RegistryValueRef(hive, subKey, valueName), command));
                }
            }
            catch
            {
                // an unreadable key must not stop the scan
            }
        }

        return entries;
    }

    private static IReadOnlyList<AutorunEntry> SafeRead(Func<IReadOnlyList<AutorunEntry>> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return Array.Empty<AutorunEntry>();
        }
    }

    private static ThreatItem? EvaluateAutorun(AutorunEntry entry, HeuristicScanOptions options, int index)
    {
        var executable = CommandLine.TryExtractExecutableAllowMissing(entry.Command);
        var exists = executable is not null && File.Exists(executable);
        var verdict = HeuristicRules.EvaluateAutorun(entry.Command, executable, exists, options.SuspiciousAutorunRoots);
        if (verdict is null)
        {
            return null;
        }

        // Only a binary dropped in Temp/Downloads is deleted along with its Run
        // value; script hosts and missing targets only lose the Run value.
        var files = verdict.ReasonKey == "Sec.Reason.AutorunTemp" && exists
            ? new[] { executable! }
            : Array.Empty<string>();

        return new ThreatItem(
            $"h-{index}",
            ThreatSource.Heuristic,
            ThreatKind.Autorun,
            verdict.Severity,
            entry.Location.ValueName,
            entry.Location.ToString(),
            verdict.ReasonKey,
            entry.Command,
            files,
            entry.Location,
            CanRemove: true);
    }

    private static void SweepFiles(
        string root,
        FileContext context,
        int maxDepth,
        List<ThreatItem> threats,
        IProgress<SecurityProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (File.Exists(root))
        {
            // Custom scan of a single file.
            AddFileThreat(Path.GetFileName(root), root, context, threats);
            return;
        }

        if (!Directory.Exists(root))
        {
            return;
        }

        var stack = new Stack<(string Directory, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = stack.Pop();
            progress?.Report(new SecurityProgress("Sec.PhaseFiles", directory));

            foreach (var entry in FastScanner.Enumerate(directory, cancellationToken))
            {
                if (entry.IsReparsePoint)
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    if (depth < maxDepth)
                    {
                        stack.Push((entry.FullPath, depth + 1));
                    }

                    continue;
                }

                AddFileThreat(entry.Name, entry.FullPath, context, threats);
            }
        }
    }

    private static void AddFileThreat(string name, string fullPath, FileContext context, List<ThreatItem> threats)
    {
        if (HeuristicRules.EvaluateFile(name, context) is not { } verdict)
        {
            return;
        }

        threats.Add(new ThreatItem(
            $"h-{threats.Count}",
            ThreatSource.Heuristic,
            ThreatKind.File,
            verdict.Severity,
            name,
            fullPath,
            verdict.ReasonKey,
            null,
            new[] { fullPath },
            null,
            CanRemove: true));
    }
}
