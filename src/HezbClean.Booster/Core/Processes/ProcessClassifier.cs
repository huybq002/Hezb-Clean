namespace HezbClean.Booster.Core.Processes;

/// <summary>
/// Safety-critical. Rule 1 (Protected) is evaluated first and always wins over user config.
/// Order: (1) Protected, (2) AutoClose, (3) Other.
/// </summary>
public sealed class ProcessClassifier(ProcessRules rules)
{
    private const string SelfPrefix = "hezbbooster";

    // The booster runs inside Hezb Cleaner (HezbClean.App) and its helpers: never slow those down.
    private const string AppPrefix = "hezbclean";

    public ProcessCategory Classify(ProcessInfo p, ClassifyContext ctx)
    {
        var name = ProcessRules.NormalizeName(p.Name);
        if (IsProtected(p, name, ctx)) return ProcessCategory.Protected;

        if (rules.DefaultAutoClose.Contains(name) || Contains(ctx.AutoCloseAdded, name))
            return Contains(ctx.AutoCloseRemoved, name) ? ProcessCategory.Other : ProcessCategory.AutoClose;

        return ProcessCategory.Other;
    }

    /// <summary>Phase 1: every launcher counts as launcher of an active game (kept Protected).</summary>
    public bool IsLauncherOfActiveGame(ProcessInfo p, ClassifyContext ctx)
        => rules.LauncherNames.Contains(ProcessRules.NormalizeName(p.Name));

    private bool IsProtected(ProcessInfo p, string name, ClassifyContext ctx)
    {
        // Unknown identity: never touch.
        if (name.Length == 0 || string.IsNullOrWhiteSpace(p.ExePath)) return true;

        if (p.IsService || p.SessionId == 0 || p.SignedByMicrosoftWindows) return true;
        if (string.IsNullOrEmpty(p.UserSid) || string.IsNullOrEmpty(ctx.ConsoleUserSid)
            || !string.Equals(p.UserSid, ctx.ConsoleUserSid, StringComparison.OrdinalIgnoreCase)) return true;

        if (rules.ProtectedNames.Contains(name) || rules.ImeNames.Contains(name)
            || rules.AntiCheatNames.Contains(name) || rules.LauncherNames.Contains(name)) return true;
        if (name.StartsWith(SelfPrefix, StringComparison.Ordinal) || name.StartsWith(AppPrefix, StringComparison.Ordinal)) return true;
        if (Contains(ctx.AntivirusExeNames, name)) return true;

        if (ctx.GameAndChildPids.Contains(p.Pid) || ctx.AudioPids.Contains(p.Pid)) return true;

        if (!string.IsNullOrEmpty(p.CompanyName)
            && rules.ProtectedCompanies.Any(c => p.CompanyName.Contains(c, StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    private static bool Contains(IEnumerable<string> list, string normalizedName)
        => list.Any(x => ProcessRules.NormalizeName(x) == normalizedName);
}
