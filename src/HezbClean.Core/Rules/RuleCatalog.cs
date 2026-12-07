using System.IO;
using HezbClean.Core.Models;

namespace HezbClean.Core.Rules;

public sealed class RuleCatalog
{
    public static RuleCatalog Default { get; } = new();

    public RuleCatalog(IEnumerable<ScanRule> rules)
    {
        All = rules.ToList();
        _byId = new Dictionary<string, ScanRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in All)
        {
            // first rule wins, matching the previous FirstOrDefault lookup
            _byId.TryAdd(rule.CategoryId, rule);
        }
    }

    private readonly Dictionary<string, ScanRule> _byId;

    private RuleCatalog()
        : this(BuildRules())
    {
    }

    public IReadOnlyList<ScanRule> All { get; }

    public ScanRule? GetRule(string categoryId)
    {
        return _byId.TryGetValue(categoryId, out var rule) ? rule : null;
    }

    public IReadOnlyList<string> ExpandRoots(ScanRule rule)
    {
        return rule.RootPatterns
            .SelectMany(ExpandPattern)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IEnumerable<string> ExpandPattern(string pattern)
    {
        var expanded = Environment.ExpandEnvironmentVariables(pattern);
        foreach (var path in ExpandWildcards(expanded))
        {
            if ((Directory.Exists(path) || File.Exists(path)) &&
                !path.TrimEnd('\\', '/').Split('\\', '/').Last().Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }
    }

    private static IEnumerable<string> ExpandWildcards(string pattern)
    {
        var star = pattern.IndexOf('*');
        if (star < 0)
        {
            yield return pattern;
            yield break;
        }

        var separator = pattern.LastIndexOf('\\', star);
        if (separator < 0)
        {
            yield break;
        }

        var basePath = pattern[..separator];
        if (!Directory.Exists(basePath))
        {
            yield break;
        }

        var nextSeparator = pattern.IndexOf('\\', star);
        var suffix = nextSeparator < 0 ? string.Empty : pattern[(nextSeparator + 1)..];

        foreach (var directory in Directory.EnumerateDirectories(basePath))
        {
            var next = suffix.Length == 0 ? directory : Path.Combine(directory, suffix);
            foreach (var expanded in ExpandWildcards(next))
            {
                yield return expanded;
            }
        }
    }

    private static IReadOnlyList<ScanRule> BuildRules()
    {
        // Chromium-family cache folders, shared by browsers and WebView2-based apps.
        // A local, not a static field: Default is built during static
        // initialization, before later static fields are assigned.
        var chromiumCacheDirs = new[]
        {
            "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache",
            "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "Media Cache"
        };

        const string chrome = @"%LOCALAPPDATA%\Google\Chrome\User Data";
        const string edge = @"%LOCALAPPDATA%\Microsoft\Edge\User Data";
        const string coc = @"%LOCALAPPDATA%\CocCoc\Browser\User Data";

        var browserRoots = new List<string>
        {
            $@"{chrome}\OptGuideOnDeviceModel",
            $@"{chrome}\OptGuideOnDeviceClassifierModel",
            $@"{chrome}\optimization_guide_model_store",
            $@"{chrome}\component_crx_cache",
            $@"{chrome}\ShaderCache",
            $@"{chrome}\GrShaderCache",
            $@"{edge}\component_crx_cache"
        };

        foreach (var cacheDir in chromiumCacheDirs)
        {
            browserRoots.Add($@"{chrome}\*\{cacheDir}");
            browserRoots.Add($@"{edge}\*\{cacheDir}");
        }

        browserRoots.Add($@"{coc}\Default\Cache");
        browserRoots.Add($@"{coc}\Default\Code Cache");
        browserRoots.Add($@"{coc}\Default\GPUCache");

        var appDataRoots = new List<string>();
        foreach (var cacheDir in chromiumCacheDirs)
        {
            appDataRoots.Add($@"%LOCALAPPDATA%\Packages\Clipchamp.Clipchamp_yxz26nhyzhsrt\LocalState\EBWebView\*\{cacheDir}");
        }

        appDataRoots.Add(@"%LOCALAPPDATA%\CapCut\User Data\Cache");
        appDataRoots.Add(@"%APPDATA%\ZaloData\Cache");
        appDataRoots.Add(@"%APPDATA%\ZaloData\logs");
        appDataRoots.Add(@"%LOCALAPPDATA%\JetBrains\*\caches");

        return new List<ScanRule>
        {
            new(
                "dev",
                "Cat.DevCaches.Name",
                "Cat.DevCaches.Desc",
                // Not Safe: Maven/NuGet folders can hold locally installed packages
                // that no server can give back, so the user has to opt in.
                SafetyLevel.Caution,
                false,
                new[]
                {
                    @"%LOCALAPPDATA%\npm-cache",
                    @"%LOCALAPPDATA%\uv\cache",
                    @"%LOCALAPPDATA%\pip\Cache",
                    @"%LOCALAPPDATA%\pnpm\store",
                    @"%LOCALAPPDATA%\pnpm-cache",
                    @"%USERPROFILE%\.gradle\caches",
                    @"%USERPROFILE%\.nuget\packages",
                    @"%USERPROFILE%\.m2\repository",
                    @"%USERPROFILE%\.bun\install\cache"
                },
                Array.Empty<string>(),
                Array.Empty<string>(),
                "Act.Dev.Title",
                "Act.Dev.Detail",
                new[] { "Warn.Dev" },
                true),
            new(
                "temp",
                "Cat.Temp.Name",
                "Cat.Temp.Desc",
                SafetyLevel.Safe,
                false,
                new[] { @"%LOCALAPPDATA%\Temp" },
                new[] { "qoder-cli" },
                Array.Empty<string>(),
                "Act.Temp.Title",
                "Act.Temp.Detail",
                Array.Empty<string>(),
                true),
            new(
                "browser",
                "Cat.Browser.Name",
                "Cat.Browser.Desc",
                SafetyLevel.Safe,
                false,
                browserRoots,
                Array.Empty<string>(),
                Array.Empty<string>(),
                "Act.Browser.Title",
                "Act.Browser.Detail",
                new[] { "Warn.Browser" },
                true),
            new(
                "appdata",
                "Cat.AppCaches.Name",
                "Cat.AppCaches.Desc",
                SafetyLevel.Caution,
                false,
                appDataRoots,
                Array.Empty<string>(),
                new[] { "idea64", "webstorm64", "pycharm64", "studio64", "CapCut", "Clipchamp", "Zalo" },
                "Act.AppCaches.Title",
                "Act.AppCaches.Detail",
                new[] { "Warn.AppData" },
                false),
            new(
                "docker",
                "Cat.Docker.Name",
                "Cat.Docker.Desc",
                SafetyLevel.Dangerous,
                false,
                new[] { @"%LOCALAPPDATA%\Docker\wsl\disk" },
                Array.Empty<string>(),
                new[] { "Docker Desktop", "com.docker.backend", "dockerd", "vmmem" },
                "Act.Docker.Title",
                "Act.Docker.Detail",
                new[] { "Warn.Docker" },
                false),
            new(
                "android",
                "Cat.Android.Name",
                "Cat.Android.Desc",
                SafetyLevel.Caution,
                false,
                new[] { @"%USERPROFILE%\.android\avd", @"%LOCALAPPDATA%\Android\Sdk" },
                Array.Empty<string>(),
                new[] { "emulator", "qemu-system-x86_64", "studio64" },
                "Act.Android.Title",
                "Act.Android.Detail",
                new[] { "Warn.Android" },
                false),
            new(
                "windows",
                "Cat.Windows.Name",
                "Cat.Windows.Desc",
                SafetyLevel.Caution,
                true,
                new[] { SystemPaths.WinReAgent, SystemPaths.SysReset, SystemPaths.HibernationFile },
                Array.Empty<string>(),
                Array.Empty<string>(),
                "Act.Windows.Title",
                "Act.Windows.Detail",
                new[] { "Warn.Admin", "Warn.Dism" },
                false)
        };
    }
}
