namespace HezbClean.Core.Security;

public enum SecurityScanMode
{
    /// <summary>Defender quick scan (memory, startup, common locations) + shallow heuristic checks. Minutes.</summary>
    Quick,

    /// <summary>Defender full scan of every drive + deep heuristic checks. Can take hours.</summary>
    Full,

    /// <summary>Defender scan of one folder or file + heuristic sweep of it.</summary>
    Custom
}

/// <param name="CustomPath">Folder or file to scan; required for <see cref="SecurityScanMode.Custom"/>.</param>
public sealed record SecurityScanRequest(SecurityScanMode Mode, string? CustomPath = null);

public enum ThreatSource
{
    Defender,
    Heuristic
}

public enum ThreatSeverity
{
    Low,
    Medium,
    High,
    Severe
}

public enum ThreatKind
{
    /// <summary>A file on disk. Removal deletes the file.</summary>
    File,

    /// <summary>A Run/RunOnce registry value. Removal deletes the value (and, for some reasons, its target file).</summary>
    Autorun,

    /// <summary>A Defender detection whose resources are not plain files (process, registry, ...).</summary>
    Other
}

/// <summary>
/// One finding of a security scan.
/// </summary>
/// <param name="Id">Stable id within one scan result.</param>
/// <param name="Name">Display name: threat name (Defender) or file/value name (heuristic).</param>
/// <param name="Path">Primary location shown to the user.</param>
/// <param name="ReasonKey">Localization key explaining why this was flagged.</param>
/// <param name="Detail">Extra non-localized detail (command line, Defender threat name, ...).</param>
/// <param name="FilesToDelete">Files removed when this threat is deleted.</param>
/// <param name="RegistryValue">Run/RunOnce value removed when this threat is deleted (Autorun only).</param>
/// <param name="CanRemove">False when HezbClean refuses to delete it (system location, non-file resource, already remediated).</param>
/// <param name="BlockedReasonKey">Localization key shown when <paramref name="CanRemove"/> is false.</param>
public sealed record ThreatItem(
    string Id,
    ThreatSource Source,
    ThreatKind Kind,
    ThreatSeverity Severity,
    string Name,
    string Path,
    string ReasonKey,
    string? Detail,
    IReadOnlyList<string> FilesToDelete,
    RegistryValueRef? RegistryValue,
    bool CanRemove,
    string? BlockedReasonKey = null);

/// <summary>A registry value, e.g. HKCU\Software\Microsoft\Windows\CurrentVersion\Run + "Updater".</summary>
public sealed record RegistryValueRef(string Hive, string SubKey, string ValueName)
{
    public bool IsMachineWide => Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase);

    /// <summary>Serialized as "HIVE\SubKey|ValueName" for the elevated helper.</summary>
    public string Serialize() => $"{Hive}\\{SubKey}|{ValueName}";

    public static RegistryValueRef? Parse(string value)
    {
        var bar = value.LastIndexOf('|');
        var slash = value.IndexOf('\\');
        if (bar <= 0 || slash <= 0 || slash >= bar)
        {
            return null;
        }

        return new RegistryValueRef(value[..slash], value[(slash + 1)..bar], value[(bar + 1)..]);
    }

    public override string ToString() => $"{Hive}\\{SubKey}\\{ValueName}";
}

public sealed record SecurityScanResult(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    DefenderStatus Defender,
    IReadOnlyList<ThreatItem> Threats);

/// <param name="Available">Defender is installed and real-time antivirus is enabled.</param>
/// <param name="Scanned">A Defender full scan ran to completion during this scan.</param>
/// <param name="MessageKey">Localization key describing why Defender was not used, if it was not.</param>
/// <param name="Detail">Raw error text, if any.</param>
public sealed record DefenderStatus(bool Available, bool Scanned, string? MessageKey, string? Detail);

/// <summary>Phase label and current location; no phase has measurable percent progress.</summary>
public sealed record SecurityProgress(string PhaseKey, string CurrentPath);

public sealed record ThreatRemovalResult(ThreatItem Threat, bool Success, string? Error);
