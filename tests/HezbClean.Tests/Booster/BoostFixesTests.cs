using System.Diagnostics;
using FluentAssertions;
using HezbClean.Booster.Core.Processes;
using HezbClean.Booster.Hosting;
using HezbClean.Booster.Platform.Audio;
using HezbClean.Booster.Platform.Games;
using HezbClean.Booster.Platform.Tweaks;

namespace HezbClean.Tests.Booster;

public class BoostFixesTests
{
    private const string Me = "S-1-5-21-1-2-3-1001";
    private static readonly ProcessClassifier Sut = new(ProcessRules.LoadEmbedded());

    private static ProcessInfo P(string name, int pid = 100)
        => new(pid, 4, name, "C:\\Prog\\x.exe", 1, Me, false, false, null);

    private static ClassifyContext Ctx(IEnumerable<int>? audio = null)
        => new(new HashSet<int>(), new HashSet<int>(audio ?? []),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), Me, [], []);

    [Theory]
    [InlineData("HezbClean.App")][InlineData("HezbClean.Elevated")][InlineData("HezbClean.Link")]
    public void HezbCleaner_ItSelf_IsNeverSlowedDown(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.Protected);

    [Theory]
    [InlineData("Discord")][InlineData("obs64")][InlineData("ts3client_win64")][InlineData("Streamlabs OBS")]
    public void VoiceAndStreamingApps_AreProtected(string name)
        => Sut.Classify(P(name), Ctx()).Should().Be(ProcessCategory.Protected);

    [Fact]
    public void AnAppPlayingAudio_IsProtected()
    {
        Sut.Classify(P("zalo", 4242), Ctx()).Should().Be(ProcessCategory.Other);
        Sut.Classify(P("zalo", 4242), Ctx(audio: [4242])).Should().Be(ProcessCategory.Protected);
    }

    [Fact]
    public void AudioSessions_NeverThrow()
    {
        var act = () => AudioSessions.ActivePids();
        act.Should().NotThrow();
        AudioSessions.ActivePids().Should().NotContain(0);
    }

    [Fact]
    public void NativeSnapshot_ListsThisProcessWithItsStartTime()
    {
        var list = ProcessWatcher.NativeSnapshot();
        list.Should().NotBeNull();
        using var me = Process.GetCurrentProcess();
        list!.Should().Contain(entry => entry.Pid == me.Id && entry.Start == me.StartTime);
        list!.Count.Should().BeGreaterThan(20);
    }

    [Fact]
    public void Watcher_FindsThisProcessPath()
    {
        var snapshot = new ProcessWatcher().Snapshot();
        snapshot.Should().Contain(entry => entry.Pid == Environment.ProcessId
            && string.Equals(entry.ExePath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MemoryIsLow_DoesNotThrow()
    {
        var act = () => BackgroundProcessTweak.MemoryIsLow();
        act.Should().NotThrow();
    }

    [Fact]
    public void GameNames_ReplaceIdFoldersAndSuiteNames()
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        if (!File.Exists(notepad)) return;

        // A store folder id is no name; a suite product name ("Microsoft® Windows®...") is not either.
        var name = GameNames.For(notepad, "32837");
        name.Should().NotBe("32837");
        name.Should().NotContain("Operating System");

        // Known titles win over folder ids and exe names.
        GameNames.For(@"H:\Game\32837\launcher\fco-vn.exe", "32837").Should().Be("FC Online");
        GameNames.For(@"C:\Riot Games\VALORANT\live\VALORANT.exe").Should().Be("VALORANT");
        GameNames.For(@"C:\LDPlayer\LDPlayer9\dnplayer.exe").Should().Be("LDPlayer");

        // A real folder name the exe cannot improve on is kept.
        GameNames.For(Path.Combine(Path.GetTempPath(), "missing", "launcher.exe"), "FC Online").Should().Be("FC Online");
    }
}
