using System.IO;

namespace HezbClean.Core;

/// <summary>
/// Single source of truth for the application's data root.
///
/// Resolution order:
///   1. %HEZB_CLEAN_ROOT% — the same environment variable the elevated helper
///      (HezbClean.Elevated) already reads, so the helper and the UI never
///      disagree about where jobs/logs live.
///   2. Fallback: %LOCALAPPDATA%\HezbClean — a per-user, machine-independent
///      location (no hard-coded drive letter).
/// </summary>
public static class AppRoot
{
    public const string EnvVarName = "HEZB_CLEAN_ROOT";

    private static readonly string RootValue = Resolve();

    public static string Root => RootValue;

    public static string Data => Path.Combine(RootValue, "data");
    public static string Logs => Path.Combine(RootValue, "logs");
    public static string Temp => Path.Combine(RootValue, "temp");
    public static string Reports => Path.Combine(RootValue, "reports");
    public static string Jobs => Path.Combine(RootValue, "jobs");
    public static string Moved => Path.Combine(RootValue, "moved");
    public static string SettingsFile => Path.Combine(Data, "settings.json");

    public static void EnsureCreated()
    {
        foreach (var path in new[] { RootValue, Data, Logs, Temp, Reports, Jobs, Moved })
        {
            Directory.CreateDirectory(path);
        }

        Environment.SetEnvironmentVariable("TEMP", Temp, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("TMP", Temp, EnvironmentVariableTarget.Process);
    }

    private static string Resolve()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return Path.GetFullPath(fromEnv);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HezbClean");
    }
}
