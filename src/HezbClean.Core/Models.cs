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

/// <param name="SubStep">Set while a multi-operation step (Windows cleanup) reports one of its operations.</param>
public sealed record ExecutionProgress(
    double Percent,
    string? CurrentActionId,
    StepStatus Status,
    HezbClean.Core.Admin.AdminOperationProgress? SubStep = null);

public sealed record ExecutionReport(
    long FreedBytes,
    int ActionsDone,
    int ActionsSkipped,
    int ActionsFailed,
    TimeSpan Duration,
    IReadOnlyList<ExecutionStep> Steps,
    bool Cancelled = false);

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

    /// <summary>Closing the window keeps the app in the notification area (Boost watches for games).</summary>
    public bool RunInBackground { get; set; } = true;

    /// <summary>Start in the notification area when Windows starts (current user).</summary>
    public bool StartWithWindows { get; set; }
}
