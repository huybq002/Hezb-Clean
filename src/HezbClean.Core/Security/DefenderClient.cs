using System.IO;
using System.Text.Json;

namespace HezbClean.Core.Security;

/// <summary>
/// Microsoft Defender integration through MpCmdRun.exe and the Defender
/// PowerShell module. Defender does the signature detection; HezbClean only
/// starts the scan, reads the detections and deletes what the user selects.
/// </summary>
public static class DefenderClient
{
    public const int ScanExitNoThreats = 0;
    public const int ScanExitThreatsFound = 2;

    /// <summary>
    /// PowerShell that prints current threats and detections as JSON. Shared with
    /// the elevated helper, which runs it when the unelevated query is denied.
    /// </summary>
    public const string ThreatQueryScript =
        "$ErrorActionPreference='Stop'; " +
        "$t=@(Get-MpThreat | Select-Object ThreatID,ThreatName,SeverityID,IsActive,Resources); " +
        "$d=@(Get-MpThreatDetection | Select-Object ThreatID,ThreatStatusID,Resources); " +
        "@{Threats=$t;Detections=$d} | ConvertTo-Json -Depth 4 -Compress";

    private const string StatusScript =
        "$ErrorActionPreference='Stop'; " +
        "Get-MpComputerStatus | Select-Object AMServiceEnabled,AntivirusEnabled | ConvertTo-Json -Compress";

    // ThreatStatusID values that mean Defender already dealt with the detection.
    private static readonly HashSet<int> RemediatedStatuses = new() { 2, 3, 4, 5, 6 };

    public static string? FindMpCmdRun()
    {
        // The platform folder holds the current engine; Program Files may be stale.
        var platformRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows Defender", "Platform");

        try
        {
            if (Directory.Exists(platformRoot))
            {
                var latest = Directory.EnumerateDirectories(platformRoot)
                    .Select(directory => (Directory: directory, Version: ParseVersion(Path.GetFileName(directory))))
                    .Where(item => item.Version is not null && File.Exists(Path.Combine(item.Directory, "MpCmdRun.exe")))
                    .OrderByDescending(item => item.Version)
                    .Select(item => Path.Combine(item.Directory, "MpCmdRun.exe"))
                    .FirstOrDefault();

                if (latest is not null)
                {
                    return latest;
                }
            }
        }
        catch
        {
            // fall back to Program Files
        }

        var programFiles = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Windows Defender", "MpCmdRun.exe");
        return File.Exists(programFiles) ? programFiles : null;
    }

    /// <summary>Returns null when Defender is usable, else a localization key and detail.</summary>
    public static async Task<(string MessageKey, string? Detail)?> CheckAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (FindMpCmdRun() is null)
        {
            return ("Sec.Defender.NotInstalled", null);
        }

        try
        {
            var (exitCode, stdout, stderr) = await RunPowerShellAsync(StatusScript, cancellationToken).ConfigureAwait(false);
            if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return ("Sec.Defender.StatusFailed", Trim(stderr));
            }

            using var document = JsonDocument.Parse(stdout);
            var root = document.RootElement;
            var serviceOn = GetBool(root, "AMServiceEnabled");
            var antivirusOn = GetBool(root, "AntivirusEnabled");
            return serviceOn && antivirusOn ? null : ("Sec.Defender.Disabled", null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return ("Sec.Defender.StatusFailed", exception.Message);
        }
    }

    /// <summary>
    /// MpCmdRun arguments for a scan mode: ScanType 1 (quick), 2 (full) or
    /// 3 (custom, one file or folder). Returns null for an unusable custom path.
    /// </summary>
    public static string? BuildScanArguments(SecurityScanRequest request)
    {
        switch (request.Mode)
        {
            case SecurityScanMode.Quick:
                return "-Scan -ScanType 1";
            case SecurityScanMode.Full:
                return "-Scan -ScanType 2";
            default:
                var path = request.CustomPath?.Trim().TrimEnd('\\');
                if (string.IsNullOrWhiteSpace(path))
                {
                    return null;
                }

                // A bare drive ("D:") must keep its separator to mean the root.
                if (path.Length == 2 && path[1] == ':')
                {
                    path += "\\";
                }

                if (path.Contains('"') || !Path.IsPathFullyQualified(path))
                {
                    return null;
                }

                // MpCmdRun reads a trailing backslash before the closing quote as
                // an escaped quote; the drive-root case is the only one left.
                return path.EndsWith('\\')
                    ? $"-Scan -ScanType 3 -File {path}"
                    : $"-Scan -ScanType 3 -File \"{path}\"";
        }
    }

    /// <summary>
    /// Runs a Defender scan for the requested mode. A full scan can take a long
    /// time. On cancellation the client is killed and the service scan cancelled.
    /// </summary>
    public static async Task<(bool Success, string? Error)> RunScanAsync(
        SecurityScanRequest request,
        CancellationToken cancellationToken)
    {
        var mpCmdRun = FindMpCmdRun();
        if (mpCmdRun is null)
        {
            return (false, "MpCmdRun.exe not found");
        }

        var arguments = BuildScanArguments(request);
        if (arguments is null)
        {
            return (false, "invalid scan path");
        }

        try
        {
            var (exitCode, stdout, stderr) = await ProcessTools
                .RunCapturedAsync(mpCmdRun, arguments, cancellationToken, killOnCancel: true)
                .ConfigureAwait(false);

            return exitCode is ScanExitNoThreats or ScanExitThreatsFound
                ? (true, null)
                : (false, Trim(stderr + stdout) ?? $"exit={exitCode}");
        }
        catch (OperationCanceledException)
        {
            await CancelServiceScanAsync(mpCmdRun).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            return (false, exception.Message);
        }
    }

    /// <summary>
    /// Queries threats without elevation. Returns the JSON, or null plus an error
    /// when the query failed (typically access denied on a standard account).
    /// </summary>
    public static async Task<(string? Json, string? Error)> QueryThreatsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var (exitCode, stdout, stderr) = await RunPowerShellAsync(ThreatQueryScript, cancellationToken)
                .ConfigureAwait(false);
            return exitCode == 0 && !string.IsNullOrWhiteSpace(stdout)
                ? (stdout.Trim(), null)
                : (null, Trim(stderr) ?? $"exit={exitCode}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return (null, exception.Message);
        }
    }

    /// <summary>
    /// Turns the <see cref="ThreatQueryScript"/> output into actionable threats.
    /// Detections Defender already remediated (cleaned, quarantined, removed,
    /// allowed, blocked) are left out.
    /// </summary>
    public static IReadOnlyList<ThreatItem> ParseThreats(
        string json,
        string windowsDirectory,
        Func<string, bool>? fileExists = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        // Get-MpThreat usually returns Resources = null: the affected files are
        // only listed on the detections (one per time the threat was seen).
        var detectionsById = new Dictionary<long, List<(int Status, List<string> Resources)>>();
        foreach (var detection in EnumerateArray(root, "Detections"))
        {
            if (TryGetLong(detection, "ThreatID") is not { } id)
            {
                continue;
            }

            if (!detectionsById.TryGetValue(id, out var list))
            {
                detectionsById[id] = list = new List<(int, List<string>)>();
            }

            list.Add(((int)(TryGetLong(detection, "ThreatStatusID") ?? 0), EnumerateStrings(detection, "Resources").ToList()));
        }

        var threats = new List<ThreatItem>();
        foreach (var threat in EnumerateArray(root, "Threats"))
        {
            if (TryGetLong(threat, "ThreatID") is not { } id)
            {
                continue;
            }

            // Detections Defender already dealt with (cleaned, quarantined,
            // removed, allowed, blocked) are not offered again; an old
            // quarantined sighting must not hide, or re-offer, a new one.
            detectionsById.TryGetValue(id, out var detections);
            var actionable = detections?.Where(item => !RemediatedStatuses.Contains(item.Status)).ToList()
                             ?? new List<(int Status, List<string> Resources)>();
            var hasDetections = detections is { Count: > 0 };
            if (hasDetections ? actionable.Count == 0 : !GetBool(threat, "IsActive"))
            {
                continue;
            }

            var name = GetString(threat, "ThreatName") ?? $"Threat {id}";
            var resources = actionable
                .SelectMany(item => item.Resources)
                .Concat(EnumerateStrings(threat, "Resources"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var files = resources
                .Select(TryGetResourceFile)
                .Where(path => path is not null)
                .Select(path => path!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (fileExists is not null && files.Count > 0)
            {
                var existing = files.Where(fileExists).ToList();
                var otherResources = resources.Any(resource => TryGetResourceFile(resource) is null);
                if (existing.Count == 0 && !otherResources)
                {
                    // Defender keeps listing a detection as active after its file
                    // was deleted by hand: nothing is left to remove.
                    continue;
                }

                files = existing;
            }

            var inSystem = files.Any(path => Cleanup.SafetyGuards.IsUnder(path, windowsDirectory));
            var canRemove = files.Count > 0 && !inSystem;
            var blockedReason = files.Count == 0
                ? "Sec.Blocked.NonFile"
                : inSystem ? "Sec.Blocked.SystemLocation" : null;

            threats.Add(new ThreatItem(
                $"d-{id}",
                ThreatSource.Defender,
                files.Count > 0 ? ThreatKind.File : ThreatKind.Other,
                MapSeverity((int)(TryGetLong(threat, "SeverityID") ?? 0)),
                name,
                files.FirstOrDefault() ?? resources.FirstOrDefault() ?? string.Empty,
                "Sec.Reason.Defender",
                resources.Count > 1 ? string.Join(Environment.NewLine, resources) : null,
                canRemove ? files : Array.Empty<string>(),
                null,
                canRemove,
                blockedReason));
        }

        return threats;
    }

    /// <summary>
    /// Extracts the file path from a Defender resource string such as
    /// "file:_C:\x.exe", "containerfile:_C:\a.zip" or "webfile:_C:\x.exe|http://...|pid:1".
    /// Non-file resources (process, regkey, ...) return null.
    /// </summary>
    public static string? TryGetResourceFile(string resource)
    {
        var separator = resource.IndexOf(":_", StringComparison.Ordinal);
        if (separator <= 0)
        {
            return null;
        }

        var scheme = resource[..separator];
        if (!scheme.Equals("file", StringComparison.OrdinalIgnoreCase) &&
            !scheme.Equals("containerfile", StringComparison.OrdinalIgnoreCase) &&
            !scheme.Equals("webfile", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = resource[(separator + 2)..];
        var bar = path.IndexOf('|');
        if (bar >= 0)
        {
            path = path[..bar];
        }

        // Archive members are reported as "C:\a.zip->inner.exe": the deletable
        // file is the container.
        var arrow = path.IndexOf("->", StringComparison.Ordinal);
        if (arrow >= 0)
        {
            path = path[..arrow];
        }

        return Path.IsPathFullyQualified(path) ? path : null;
    }

    private static ThreatSeverity MapSeverity(int severityId) => severityId switch
    {
        1 => ThreatSeverity.Low,
        2 => ThreatSeverity.Medium,
        4 => ThreatSeverity.High,
        5 => ThreatSeverity.Severe,
        _ => ThreatSeverity.Medium
    };

    private static async Task CancelServiceScanAsync(string mpCmdRun)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await ProcessTools.RunCapturedAsync(mpCmdRun, "-Scan -Cancel", timeout.Token, killOnCancel: true)
                .ConfigureAwait(false);
        }
        catch
        {
            // best effort: the service scan stops on its own eventually
        }
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(
        string script,
        CancellationToken cancellationToken)
        => ProcessTools.RunCapturedAsync(
            "powershell",
            $"-NoProfile -NonInteractive -Command \"{script}\"",
            cancellationToken,
            killOnCancel: true);

    private static Version? ParseVersion(string? value)
        => Version.TryParse(value?.Split('-')[0], out var version) ? version : null;

    private static string? Trim(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IEnumerable<JsonElement> EnumerateArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return Array.Empty<JsonElement>();
        }

        return value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().ToArray(),
            JsonValueKind.Object => new[] { value },
            _ => Array.Empty<JsonElement>()
        };
    }

    private static IEnumerable<string> EnumerateStrings(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            yield break;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            yield return value.GetString()!;
            yield break;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                yield return item.GetString()!;
            }
        }
    }

    private static long? TryGetLong(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number &&
           value.TryGetInt64(out var number)
            ? number
            : null;

    private static string? GetString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool GetBool(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;
}
