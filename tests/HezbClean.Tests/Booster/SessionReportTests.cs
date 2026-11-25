using FluentAssertions;
using HezbClean.Booster.Core.Sessions;

namespace HezbClean.Tests.Booster;

public sealed class SessionReportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hezb-sessions-" + Guid.NewGuid().ToString("N"));

    public SessionReportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static List<SessionSample> Samples(int n, double cpu = 30, double ram = 50, double? gateway = 5, double? target = 30) =>
        Enumerable.Range(0, n).Select(_ => new SessionSample(cpu, ram, gateway, target)).ToList();

    // ---- analyzer ----

    [Fact]
    public void Healthy_WhenNothingIsWrong()
    {
        var s = Samples(30);
        SessionAnalyzer.Verdicts(s, SessionAnalyzer.Summarize(s)).Should().Equal("Healthy");
    }

    [Fact]
    public void TooShort_BelowFiveSamples()
    {
        var s = Samples(4);
        SessionAnalyzer.Verdicts(s, SessionAnalyzer.Summarize(s)).Should().Equal("TooShort");
    }

    [Fact]
    public void LowRam_NeedsAFifthOfTheSessionUnderFivePercentFree()
    {
        var s = Samples(10, ram: 50);
        for (var i = 0; i < 2; i++) s[i] = s[i] with { RamUsedPercent = 97 }; // 20%
        SessionAnalyzer.Verdicts(s, SessionAnalyzer.Summarize(s)).Should().Contain("LowRam");

        var brief = Samples(10, ram: 50);
        brief[0] = brief[0] with { RamUsedPercent = 99 }; // 10%
        SessionAnalyzer.Verdicts(brief, SessionAnalyzer.Summarize(brief)).Should().NotContain("LowRam");
    }

    [Fact]
    public void CpuBound_WhenAverageIsAboveNinety()
    {
        var s = Samples(10, cpu: 95);
        SessionAnalyzer.Verdicts(s, SessionAnalyzer.Summarize(s)).Should().Contain("CpuBound");
    }

    [Fact]
    public void Wifi_CongestedAndUnstable()
    {
        var congested = Samples(10, gateway: 40);
        SessionAnalyzer.Verdicts(congested, SessionAnalyzer.Summarize(congested))
            .Should().Contain("WifiCongested").And.NotContain("WifiUnstable");

        var jumpy = Samples(10);
        for (var i = 0; i < jumpy.Count; i++) jumpy[i] = jumpy[i] with { GatewayMs = i % 2 == 0 ? 2 : 50 };
        var summary = SessionAnalyzer.Summarize(jumpy);
        summary.GatewayJitterMs.Should().BeApproximately(48, 0.01);
        SessionAnalyzer.Verdicts(jumpy, summary).Should().Contain("WifiUnstable");
    }

    [Fact]
    public void PacketLoss_CountsMissingTargetReplies()
    {
        var s = Samples(50);
        s[3] = s[3] with { TargetMs = null };
        s[9] = s[9] with { TargetMs = null }; // 4%
        var summary = SessionAnalyzer.Summarize(s);
        summary.TargetLossPercent.Should().BeApproximately(4, 0.01);
        SessionAnalyzer.Verdicts(s, summary).Should().Contain("PacketLoss");
    }

    [Fact]
    public void PacketLoss_IgnoredInShortSessions()
    {
        var s = Samples(13);
        s[2] = s[2] with { TargetMs = null }; // 7.7% of only 13 seconds
        SessionAnalyzer.Verdicts(s, SessionAnalyzer.Summarize(s)).Should().Equal("Healthy");
    }

    [Fact]
    public void Summary_WithoutPing_HasNullPingFields()
    {
        var s = Samples(10, gateway: null, target: null);
        var summary = SessionAnalyzer.Summarize(s);
        summary.GatewayAvgMs.Should().BeNull();
        summary.TargetAvgMs.Should().BeNull();
    }

    [Fact]
    public void Downsample_KeepsEndsAndCapsLength()
    {
        var s = Enumerable.Range(0, 1000).Select(i => new SessionSample(i, 0, null, null)).ToList();
        var d = SessionAnalyzer.Downsample(s, 120);
        d.Should().HaveCount(120);
        d[0].CpuPercent.Should().Be(0);
        d[^1].CpuPercent.Should().Be(999);
        SessionAnalyzer.Downsample(Samples(10), 120).Should().HaveCount(10);
    }

    // ---- store ----

    private SessionRecord Record(DateTimeOffset start) =>
        SessionAnalyzer.Build(start, start.AddMinutes(5), "Game", Samples(10));

    [Fact]
    public void Store_KeepsNewestFifty_AndRoundTrips()
    {
        var store = new SessionStore(Path.Combine(_dir, "sessions.json"));
        var t0 = DateTimeOffset.Now.AddDays(-1);
        for (var i = 0; i < 55; i++) store.Add(Record(t0.AddMinutes(i)));

        var all = store.Load();
        all.Should().HaveCount(50);
        all[0].Start.Should().Be(t0.AddMinutes(54), "newest first");
        all[^1].Start.Should().Be(t0.AddMinutes(5));
        all[0].Title.Should().Be("Game");
        all[0].Samples.Should().NotBeEmpty();
    }

    [Fact]
    public void Store_DamagedFile_StartsFresh_AndKeepsBackup()
    {
        var path = Path.Combine(_dir, "sessions.json");
        File.WriteAllText(path, "{ not json");
        var store = new SessionStore(path);

        store.Load().Should().BeEmpty();
        File.Exists(path + ".bak").Should().BeTrue();
        store.Add(Record(DateTimeOffset.Now));
        store.Load().Should().HaveCount(1);
    }

    [Fact]
    public void Store_Clear_RemovesHistory()
    {
        var store = new SessionStore(Path.Combine(_dir, "sessions.json"));
        store.Add(Record(DateTimeOffset.Now));
        store.Clear();
        store.Load().Should().BeEmpty();
    }
}
