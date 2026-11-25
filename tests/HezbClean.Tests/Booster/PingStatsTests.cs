using FluentAssertions;
using HezbClean.Booster.Core.Network;

namespace HezbClean.Tests.Booster;

public class PingStatsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static PingSample S(int sec, double? rtt) => new(T0.AddSeconds(sec), rtt);

    [Fact]
    public void PingStats_Jitter_IsMeanAbsDiff()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        st.Add(S(0, 20)); st.Add(S(1, 30)); st.Add(S(2, 20)); st.Add(S(3, 40));
        var r = st.Summarize(T0.AddSeconds(3));
        r.JitterMs.Should().BeApproximately(13.333, 0.01);
        r.AvgMs.Should().BeApproximately(27.5, 0.001);
        r.Samples.Should().Be(4);
    }

    [Fact]
    public void PingStats_LossPercent_CountsNulls()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        st.Add(S(0, 20)); st.Add(S(1, 30)); st.Add(S(2, null)); st.Add(S(3, 40));
        var r = st.Summarize(T0.AddSeconds(3));
        r.LossPercent.Should().Be(25);
        r.AvgMs.Should().BeApproximately(30, 0.001);
        r.Samples.Should().Be(4);
    }

    [Fact]
    public void PingStats_Jitter_NullBreaksConsecutivePair()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        st.Add(S(0, 10)); st.Add(S(1, null)); st.Add(S(2, 50)); st.Add(S(3, 60));
        st.Summarize(T0.AddSeconds(3)).JitterMs.Should().BeApproximately(10, 0.001);
    }

    [Fact]
    public void PingStats_SingleSuccess_JitterNull()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        st.Add(S(0, 25));
        var r = st.Summarize(T0);
        r.JitterMs.Should().BeNull();
        r.AvgMs.Should().Be(25);
    }

    [Fact]
    public void PingStats_AllLost_AvgNullLoss100()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        st.Add(S(0, null)); st.Add(S(1, null));
        var r = st.Summarize(T0.AddSeconds(1));
        r.AvgMs.Should().BeNull();
        r.JitterMs.Should().BeNull();
        r.LossPercent.Should().Be(100);
        r.Samples.Should().Be(2);
    }

    [Fact]
    public void PingStats_DropsSamplesOutsideWindow()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        st.Add(S(0, 500)); st.Add(S(10, 20)); st.Add(S(40, 30));
        var r = st.Summarize(T0.AddSeconds(45)); // cutoff = t+15 -> only the t+40 sample remains
        r.Samples.Should().Be(1);
        r.AvgMs.Should().Be(30);
    }

    [Fact]
    public void PingStats_Empty_ReturnsNullsZeroSamples()
    {
        var r = new PingStats(TimeSpan.FromSeconds(30)).Summarize(T0);
        r.AvgMs.Should().BeNull();
        r.JitterMs.Should().BeNull();
        r.LossPercent.Should().Be(0);
        r.Samples.Should().Be(0);
    }

    [Fact]
    public async Task PingStats_ConcurrentAddAndSummarize_DoesNotThrow()
    {
        var st = new PingStats(TimeSpan.FromSeconds(30));
        var add = Task.Run(() => { for (var i = 0; i < 5000; i++) st.Add(S(i % 20, i % 7 == 0 ? null : i % 50)); });
        var sum = Task.Run(() => { for (var i = 0; i < 5000; i++) st.Summarize(T0.AddSeconds(20)); });
        await Task.WhenAll(add, sum);
    }
}
