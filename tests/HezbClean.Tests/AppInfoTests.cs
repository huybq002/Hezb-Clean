using HezbClean.Core;
using Xunit;

namespace HezbClean.Tests;

public sealed class AppInfoTests
{
    [Fact]
    public void Version_IsPlainSemVer_WithoutTheCommitSuffix()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", AppInfo.Version);
        Assert.DoesNotContain("+", AppInfo.Version);
    }

    [Fact]
    public void Version_MatchesTheSingleSourceInDirectoryBuildProps()
    {
        var directory = AppContext.BaseDirectory;
        string? props = null;
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, "Directory.Build.props");
            if (File.Exists(candidate))
            {
                props = candidate;
                break;
            }
        }

        Assert.NotNull(props);
        var declared = System.Xml.Linq.XDocument.Load(props!)
            .Descendants("Version").Select(element => element.Value.Trim()).First();
        Assert.Equal(declared, AppInfo.Version);
    }

    [Fact]
    public void UserAgent_CarriesTheVersion()
        => Assert.Equal($"HezbCleaner/{AppInfo.Version}", AppInfo.UserAgent);

    [Fact]
    public void NoProjectKeepsItsOwnVersion()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "HezbClean.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        foreach (var project in Directory.GetFiles(Path.Combine(root!.FullName, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("<Version>", File.ReadAllText(project));
        }
    }
}
