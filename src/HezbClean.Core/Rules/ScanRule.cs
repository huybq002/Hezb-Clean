using HezbClean.Core.Models;

namespace HezbClean.Core.Rules;

public sealed record ScanRule(
    string CategoryId,
    string NameKey,
    string DescriptionKey,
    SafetyLevel Safety,
    bool RequiresAdmin,
    IReadOnlyList<string> RootPatterns,
    IReadOnlyList<string> ExcludeNames,
    IReadOnlyList<string> ProcessGuards,
    string ActionTitleKey,
    string ActionDetailKey,
    IReadOnlyList<string> WarningKeys,
    bool SafeInQuickScan);
