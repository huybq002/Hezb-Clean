using System.IO;

namespace HezbClean.App.Services;

public static class AppPaths
{
    public const string Root = @"H:\HezbClean";

    public static string Data => Path.Combine(Root, "data");
    public static string Logs => Path.Combine(Root, "logs");
    public static string Temp => Path.Combine(Root, "temp");
    public static string Reports => Path.Combine(Root, "reports");
    public static string SettingsFile => Path.Combine(Data, "settings.json");

    public static void EnsureCreated()
    {
        foreach (var path in new[] { Root, Data, Logs, Temp, Reports })
        {
            Directory.CreateDirectory(path);
        }

        Environment.SetEnvironmentVariable("TEMP", Temp, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("TMP", Temp, EnvironmentVariableTarget.Process);
    }
}
