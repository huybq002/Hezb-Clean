using System.IO;

namespace HezbClean.Core.Security;

/// <summary>Where a file was found; drives which file rules apply.</summary>
public enum FileContext
{
    /// <summary>Temp, Downloads, Desktop (recursive sweep).</summary>
    Sweep,

    /// <summary>A Startup folder: anything executable there runs at logon.</summary>
    Startup,

    /// <summary>Directly in the root of %APPDATA% or %LOCALAPPDATA%.</summary>
    AppDataRoot
}

public sealed record HeuristicVerdict(ThreatSeverity Severity, string ReasonKey);

/// <summary>
/// Pure, side-effect-free detection rules. Kept conservative: every rule
/// targets a pattern that legitimate software rarely uses, because users
/// delete what is flagged.
/// </summary>
public static class HeuristicRules
{
    private const char RightToLeftOverride = '‮';

    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".scr", ".pif", ".com", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".ps1"
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".mp3", ".mp4", ".avi", ".mkv", ".zip", ".rar"
    };

    private static readonly string[] ScriptHosts = { "wscript.exe", "cscript.exe", "mshta.exe" };

    private static readonly string[] PowerShellRedFlags =
    {
        "-enc ", "-encodedcommand", "-e ", "-w hidden", "-windowstyle hidden", "-win hidden",
        "downloadstring", "downloadfile", "invoke-expression", "iex(", "iex ", "frombase64string"
    };

    public static bool IsExecutableExtension(string fileName)
        => ExecutableExtensions.Contains(Path.GetExtension(fileName));

    public static HeuristicVerdict? EvaluateFile(string fileName, FileContext context)
    {
        if (fileName.Contains(RightToLeftOverride))
        {
            // "invoice‮fdp.exe" displays as "invoiceexe.pdf".
            return new HeuristicVerdict(ThreatSeverity.High, "Sec.Reason.Rtlo");
        }

        var extension = Path.GetExtension(fileName);
        if (!ExecutableExtensions.Contains(extension))
        {
            return null;
        }

        var inner = Path.GetExtension(Path.GetFileNameWithoutExtension(fileName));
        if (DocumentExtensions.Contains(inner))
        {
            // "report.pdf.exe": shown as "report.pdf" when extensions are hidden.
            return new HeuristicVerdict(ThreatSeverity.High, "Sec.Reason.DoubleExtension");
        }

        return context switch
        {
            FileContext.Startup => new HeuristicVerdict(ThreatSeverity.Medium, "Sec.Reason.StartupScript"),
            FileContext.AppDataRoot => new HeuristicVerdict(ThreatSeverity.Medium, "Sec.Reason.AppDataRootExe"),
            FileContext.Sweep when extension.Equals(".scr", StringComparison.OrdinalIgnoreCase) ||
                                   extension.Equals(".pif", StringComparison.OrdinalIgnoreCase)
                => new HeuristicVerdict(ThreatSeverity.Medium, "Sec.Reason.RiskyExtension"),
            _ => null
        };
    }

    /// <param name="command">The Run/RunOnce value data.</param>
    /// <param name="executable">Executable parsed from the command, or null.</param>
    /// <param name="executableExists">Whether that executable exists on disk.</param>
    /// <param name="suspiciousRoots">Temp/Downloads roots where autostart binaries should not live.</param>
    public static HeuristicVerdict? EvaluateAutorun(
        string command,
        string? executable,
        bool executableExists,
        IReadOnlyCollection<string> suspiciousRoots)
    {
        var lower = command.ToLowerInvariant();

        if (executable is not null &&
            ScriptHosts.Any(host => Path.GetFileName(executable).Equals(host, StringComparison.OrdinalIgnoreCase)))
        {
            return new HeuristicVerdict(ThreatSeverity.High, "Sec.Reason.AutorunScriptHost");
        }

        if ((lower.Contains("powershell") || lower.Contains("pwsh")) &&
            PowerShellRedFlags.Any(flag => lower.Contains(flag)))
        {
            return new HeuristicVerdict(ThreatSeverity.High, "Sec.Reason.AutorunPowerShell");
        }

        if (executable is null)
        {
            return null;
        }

        if (suspiciousRoots.Any(root => IsUnder(executable, root)))
        {
            return new HeuristicVerdict(ThreatSeverity.High, "Sec.Reason.AutorunTemp");
        }

        return executableExists ? null : new HeuristicVerdict(ThreatSeverity.Low, "Sec.Reason.AutorunOrphan");
    }

    private static bool IsUnder(string path, string root) => Cleanup.SafetyGuards.IsUnder(path, root);
}
