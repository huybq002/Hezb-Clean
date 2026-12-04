using System.Reflection;

namespace HezbClean.Core;

/// <summary>
/// The app's version, read from the assembly. The single source is <c>Directory.Build.props</c>;
/// no screen or string carries its own copy.
/// </summary>
public static class AppInfo
{
    /// <summary>"1.2.0" (the git commit suffix of the informational version is dropped).</summary>
    public static string Version { get; } = Read();

    private static string Read()
    {
        var assembly = typeof(AppInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = informational ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var plus = version.IndexOf('+');
        return plus >= 0 ? version[..plus] : version;
    }

    /// <summary>User agent for the app's own web requests.</summary>
    public static string UserAgent => $"HezbCleaner/{Version}";
}
