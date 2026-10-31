using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

namespace HezbClean.Core.Sample;

public static class DemoData
{
    public static IReadOnlyList<ScanCategory> CreateCategories()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        static ScanItem Item(string name, string path, long size) => new(name, path, size);

        return new List<ScanCategory>
        {
            new(
                "dev",
                "Cat.DevCaches.Name",
                "Cat.DevCaches.Desc",
                20_840_000_000L,
                286_400,
                SafetyLevel.Safe,
                false,
                Path.Combine(user, ".gradle"),
                new[]
                {
                    Item("npm-cache", Path.Combine(local, "npm-cache"), 6_800_000_000L),
                    Item("uv cache", Path.Combine(local, "uv", "cache"), 4_770_000_000L),
                    Item("Gradle caches", Path.Combine(user, ".gradle", "caches"), 2_220_000_000L),
                    Item("NuGet packages", Path.Combine(user, ".nuget", "packages"), 1_770_000_000L),
                    Item("Maven repository", Path.Combine(user, ".m2", "repository"), 1_410_000_000L),
                    Item("pip cache", Path.Combine(local, "pip"), 920_000_000L),
                    Item("Bun cache", Path.Combine(user, ".bun", "install", "cache"), 816_000_000L)
                }),
            new(
                "docker",
                "Cat.Docker.Name",
                "Cat.Docker.Desc",
                19_990_000_000L,
                12,
                SafetyLevel.Dangerous,
                false,
                Path.Combine(local, "Docker", "wsl"),
                new[]
                {
                    Item("docker_data.vhdx", Path.Combine(local, "Docker", "wsl", "disk", "docker_data.vhdx"), 19_493_000_000L),
                    Item("wsl distro", Path.Combine(local, "Docker", "wsl", "main"), 128_000_000L)
                }),
            new(
                "android",
                "Cat.Android.Name",
                "Cat.Android.Desc",
                23_830_000_000L,
                128,
                SafetyLevel.Caution,
                false,
                Path.Combine(user, ".android", "avd"),
                new[]
                {
                    Item("Pixel_3a_API_34.avd", Path.Combine(user, ".android", "avd", "Pixel_3a_API_34_extension_level_7_x86_64.avd"), 13_591_000_000L),
                    Item("Android SDK", Path.Combine(local, "Android", "Sdk"), 8_645_000_000L)
                }),
            new(
                "browser",
                "Cat.Browser.Name",
                "Cat.Browser.Desc",
                9_020_000_000L,
                42,
                SafetyLevel.Safe,
                false,
                Path.Combine(local, "Google", "Chrome", "User Data"),
                new[]
                {
                    Item("Chrome — Profile 2", Path.Combine(local, "Google", "Chrome", "User Data", "Profile 2"), 6_410_000_000L),
                    Item("Chrome — OptGuide model", Path.Combine(local, "Google", "Chrome", "User Data", "OptGuideOnDeviceModel"), 4_073_000_000L),
                    Item("Chrome — Profile 7", Path.Combine(local, "Google", "Chrome", "User Data", "Profile 7"), 2_486_000_000L),
                    Item("Edge — Default", Path.Combine(local, "Microsoft", "Edge", "User Data", "Default"), 1_248_000_000L)
                }),
            new(
                "appdata",
                "Cat.AppCaches.Name",
                "Cat.AppCaches.Desc",
                22_120_000_000L,
                86,
                SafetyLevel.Caution,
                false,
                Path.Combine(local, "Packages"),
                new[]
                {
                    Item("Clipchamp cache", Path.Combine(local, "Packages", "Clipchamp.Clipchamp_yxz26nhyzhsrt", "LocalState", "EBWebView"), 10_128_000_000L),
                    Item("CapCut", Path.Combine(local, "CapCut"), 7_000_000_000L),
                    Item("Zalo media", Path.Combine(roaming, "ZaloData", "media"), 5_370_000_000L),
                    Item("JetBrains caches", Path.Combine(local, "JetBrains"), 3_330_000_000L)
                }),
            new(
                "temp",
                "Cat.Temp.Name",
                "Cat.Temp.Desc",
                3_865_000_000L,
                15_200,
                SafetyLevel.Safe,
                false,
                Path.Combine(local, "Temp"),
                new[]
                {
                    Item(".NET installer temp", Path.Combine(local, "Temp", "o42hcam1"), 2_592_000_000L),
                    Item("VS Code installer temp", Path.Combine(local, "Temp", "vscode-stable-user-x64"), 240_000_000L)
                }),
            new(
                "windows",
                "Cat.Windows.Name",
                "Cat.Windows.Desc",
                8_590_000_000L,
                9,
                SafetyLevel.Caution,
                true,
                @"C:\$WinREAgent",
                new[]
                {
                    Item("hiberfil.sys", @"C:\hiberfil.sys", 6_300_000_000L),
                    Item("$WinREAgent", @"C:\$WinREAgent", 1_727_000_000L),
                    Item("$SysReset", @"C:\$SysReset", 112_000_000L)
                }),
            new(
                "keep",
                "Cat.Keep.Name",
                "Cat.Keep.Desc",
                16_100_000_000L,
                2_400,
                SafetyLevel.Keep,
                false,
                Path.Combine(user, "OneDrive"),
                new[]
                {
                    Item("OneDrive", Path.Combine(user, "OneDrive"), 1_000_000_000L),
                    Item("Documents", Path.Combine(user, "Documents"), 13_000_000L),
                    Item("Pictures", Path.Combine(user, "OneDrive", "Pictures"), 0L)
                })
        };
    }

    public static ScanResult CreateScanResult(string drive = "C:")
    {
        var categories = CreateCategories();
        var total = categories.Where(c => c.Safety != SafetyLevel.Keep).Sum(c => c.SizeBytes);
        var files = categories.Sum(c => c.ItemCount);
        var now = DateTimeOffset.Now;
        return new ScanResult(drive, now.AddSeconds(-8), now, total, files, categories, true);
    }

    public static IReadOnlyList<CleanupAction> CreateActions(IEnumerable<ScanCategory> categories)
    {
        return CleanupPlanner.CreateActions(categories, true, RuleCatalog.Default);
    }

    public static ExecutionReport CreateDemoReport()
    {
        var actions = CreateActions(CreateCategories().Where(c => c.Safety != SafetyLevel.Keep));
        var steps = actions
            .Select(a => new ExecutionStep(a.Id, a.TitleKey, a.EstimatedBytes, StepStatus.Done, "Exec.DoneMessage"))
            .ToList();
        return new ExecutionReport(
            actions.Sum(a => a.EstimatedBytes),
            actions.Count,
            0,
            0,
            TimeSpan.FromSeconds(11),
            steps);
    }
}
