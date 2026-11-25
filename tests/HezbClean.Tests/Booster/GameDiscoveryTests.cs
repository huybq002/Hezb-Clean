using FluentAssertions;
using HezbClean.Booster.Core.Games;
using HezbClean.Booster.Platform.Games;

namespace HezbClean.Tests.Booster;

public sealed class GameDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hezb-games-" + Guid.NewGuid().ToString("N"));

    public GameDiscoveryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Make(string relative, int bytes)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    // ---- scanner ----

    [Fact]
    public void Scan_PicksLargestPlausibleExe_AndSkipsHelpers()
    {
        var main = Make(@"common\Cool Game\bin\CoolGame.exe", 5000);
        Make(@"common\Cool Game\unins000.exe", 9000);
        Make(@"common\Cool Game\vc_redist.x64.exe", 9000);
        Make(@"common\Cool Game\CrashReportClient.exe", 9000);
        Make(@"common\Cool Game\EasyAntiCheat_Setup.exe", 9000);
        Make(@"common\Cool Game\Launcher.exe", 100);

        var games = new GameScanner([new GameRoot("Steam", Path.Combine(_root, "common"))]).Scan();

        games.Should().ContainSingle();
        games[0].Name.Should().Be("Cool Game");
        games[0].ExePath.Should().Be(main);
        games[0].Source.Should().Be("Steam");
    }

    [Fact]
    public void Scan_IgnoresFoldersWithoutExe_AndMissingRoots()
    {
        Directory.CreateDirectory(Path.Combine(_root, "common", "Empty"));
        Make(@"common\Docs\readme.txt", 10);

        new GameScanner([
            new GameRoot("Steam", Path.Combine(_root, "common")),
            new GameRoot("Epic", Path.Combine(_root, "does-not-exist")),
        ]).Scan().Should().BeEmpty();
    }

    [Fact]
    public void Scan_SkipsGamesAlreadyOnTheList()
    {
        var exe = Make(@"common\Listed\Listed.exe", 100);
        Make(@"common\New\New.exe", 100);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PathNormalizer.Normalize(exe) };

        var games = new GameScanner([new GameRoot("Steam", Path.Combine(_root, "common"))]).Scan(listed);

        games.Select(g => g.Name).Should().Equal("New");
    }

    [Fact]
    public void Scan_GameFolderRoot_IsTreatedAsTheGameItself()
    {
        Make(@"epic\Fortnite\FortniteClient.exe", 100);
        var games = new GameScanner([new GameRoot("Epic", Path.Combine(_root, "epic", "Fortnite"), IsGameFolder: true)]).Scan();
        games.Single().Name.Should().Be("Fortnite");
    }

    // ---- advisor ----

    [Fact]
    public void Advisor_WarnsHddWhenSsdWithRoomExists()
    {
        var w = GameAdvisor.Evaluate(new DriveFacts("D:", true, 50), [new DriveFacts("C:", false, 40)]);
        w.Should().ContainSingle(x => x.Kind == GameWarningKind.OnHdd);
    }

    [Fact]
    public void Advisor_NoHddWarning_WhenNoSsdOrSsdIsFull()
    {
        GameAdvisor.Evaluate(new DriveFacts("D:", true, 50), []).Should().BeEmpty();
        GameAdvisor.Evaluate(new DriveFacts("D:", true, 50), [new DriveFacts("C:", false, 5)])
            .Should().NotContain(x => x.Kind == GameWarningKind.OnHdd);
        GameAdvisor.Evaluate(new DriveFacts("D:", true, 50), [new DriveFacts("C:", true, 80)])
            .Should().BeEmpty("the other drive is also an HDD");
    }

    [Fact]
    public void Advisor_WarnsWhenGameDriveIsUnderTenPercentFree()
    {
        GameAdvisor.Evaluate(new DriveFacts("C:", false, 9.9), []).Should().ContainSingle(x => x.Kind == GameWarningKind.DriveFull);
        GameAdvisor.Evaluate(new DriveFacts("C:", false, 10), []).Should().BeEmpty();
    }

    [Fact]
    public void Advisor_RespectsGameSizeFit()
    {
        var w = GameAdvisor.Evaluate(new DriveFacts("D:", true, 50), [new DriveFacts("C:", false, 40)], _ => false);
        w.Should().BeEmpty();
    }
}
