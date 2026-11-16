namespace HezbClean.Core.Models;

public enum SafetyLevel
{
    Safe,
    Caution,
    Dangerous,
    Keep
}

public sealed record ScanItem(string Name, string Path, long SizeBytes, IReadOnlyList<string>? Tags = null);

public sealed record ScanCategory(
    string Id,
    string NameKey,
    string DescriptionKey,
    long SizeBytes,
    int ItemCount,
    SafetyLevel Safety,
    bool RequiresAdmin,
    string Path,
    IReadOnlyList<ScanItem> Items,
    IReadOnlyList<string>? Tags = null);

public sealed record ScanProgress(
    double Percent,
    string PhaseKey,
    string CurrentPath,
    long BytesScanned,
    int FilesScanned);

public sealed record ScanResult(
    string Drive,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    long TotalBytes,
    int TotalFiles,
    IReadOnlyList<ScanCategory> Categories,
    bool IsPreview = false);

public sealed record CleanupAction(
    string Id,
    string CategoryId,
    string TitleKey,
    string DetailKey,
    long EstimatedBytes,
    SafetyLevel Safety,
    bool RequiresAdmin,
    string Kind,
    IReadOnlyList<string> WarningKeys,
    bool IsPreview = false,
    IReadOnlyList<string>? Targets = null,
    string? Command = null);

public sealed record CleanupPlan(IReadOnlyList<CleanupAction> Actions);

public enum StepStatus
{
    Pending,
    Running,
    Done,
    Skipped,
    Failed
}

public sealed record ExecutionStep(
    string ActionId,
    string TitleKey,
    long Bytes,
    StepStatus Status,
    string? MessageKey,
    string? MessageText = null);

public sealed record ExecutionProgress(
    double Percent,
    string? CurrentActionId,
    StepStatus Status);

public sealed record ExecutionReport(
    long FreedBytes,
    int ActionsDone,
    int ActionsSkipped,
    int ActionsFailed,
    TimeSpan Duration,
    IReadOnlyList<ExecutionStep> Steps);

public sealed class AppSettings
{
    public string Language { get; set; } = "vi-VN";

    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>
    /// StartMenuInternet key of the browser Link Guard forwards safe links to.
    /// Empty: the browser that was the Windows default when protection was enabled, else Edge.
    /// </summary>
    public string LinkGuardBrowser { get; set; } = string.Empty;
    public int Parallelism { get; set; } = 4;
    public string RelocateRoot { get; set; } = HezbClean.Core.AppRoot.Moved;
    public int ScheduledScanHours { get; set; }

    /// <summary>
    /// Timeout (minutes) for the admin helper's DISM component-store analyze step.
    /// </summary>
    public int? AdminDismAnalyzeTimeoutMinutes { get; set; } = 15;

    /// <summary>
    /// Timeout (minutes) for the admin helper's DISM component cleanup step.
    /// </summary>
    public int? AdminDismCleanupTimeoutMinutes { get; set; } = 45;

    /// <summary>
    /// Timeout (minutes) for the admin helper's Disk Cleanup (cleanmgr) step.
    /// </summary>
    public int? AdminDiskCleanupTimeoutMinutes { get; set; } = 20;
}
