using System.IO;
using HezbClean.Core;

namespace HezbClean.App.Services;

/// <summary>
/// Path facade kept for callers inside the WPF app. The actual layout and
/// resolution live in <see cref="AppRoot"/> (Core) so the UI and the elevated
/// helper share one source of truth.
/// </summary>
public static class AppPaths
{
    public static string Root => AppRoot.Root;
    public static string Data => AppRoot.Data;
    public static string Logs => AppRoot.Logs;
    public static string Temp => AppRoot.Temp;
    public static string Reports => AppRoot.Reports;
    public static string Moved => AppRoot.Moved;
    public static string SettingsFile => AppRoot.SettingsFile;

    public static void EnsureCreated() => AppRoot.EnsureCreated();
}