using FluentAssertions;
using HezbClean.Booster.Core.Configuration;

namespace HezbClean.Tests.Booster;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hezb-settings-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    public SettingsStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void SettingsStore_RoundTrip_PreservesGamesAndToggles()
    {
        var id = Guid.NewGuid();
        var s = new Settings
        {
            ThermalMode = ThermalMode.Cool,
            PingTarget = "8.8.8.8",
            PingEnabled = false,
            TweakEnabled = { ["boost.power"] = true, ["boost.standby"] = false },
            AutoCloseAdded = { "foo.exe" },
            AutoCloseRemoved = { "bar.exe" },
            Games =
            {
                new GameEntry
                {
                    Id = id, ExePath = @"D:\Trò chơi\a.exe", DisplayName = "Game Á", IsTrigger = false,
                    TweakOverrides = { ["boost.priority"] = false },
                },
            },
        };
        var store = new SettingsStore(FilePath);
        store.Save(s);
        var loaded = store.LoadOrCreate(() => throw new InvalidOperationException("factory must not be called"));

        loaded.Should().BeEquivalentTo(s);
        File.ReadAllText(FilePath).Should().Contain("\"Cool\"");
        Directory.GetFiles(_dir).Should().ContainSingle("no temp files may remain");
    }

    [Fact]
    public void SettingsStore_MissingFile_UsesFactory()
    {
        var made = new Settings { PingTarget = "9.9.9.9" };
        new SettingsStore(FilePath).LoadOrCreate(() => made).Should().BeSameAs(made);
    }

    [Fact]
    public void SettingsStore_CorruptFile_FallsBackToFactoryAndKeepsBackup()
    {
        File.WriteAllText(FilePath, "{ not json !!");
        var made = new Settings { PingTarget = "9.9.9.9" };

        var result = new SettingsStore(FilePath).LoadOrCreate(() => made);

        result.Should().BeSameAs(made);
        File.Exists(FilePath + ".bak").Should().BeTrue();
        File.ReadAllText(FilePath + ".bak").Should().Be("{ not json !!");
        File.Exists(FilePath).Should().BeFalse();
    }
}
