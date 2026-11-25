namespace HezbClean.Booster.Core.Network;

/// <summary>RttMs null = packet lost.</summary>
public sealed record PingSample(DateTimeOffset At, double? RttMs);

public sealed record PingSummary(double? AvgMs, double? JitterMs, double LossPercent, int Samples);

/// <summary>
/// Sliding-window ping statistics. Jitter = mean |rtt[i] - rtt[i-1]| over consecutive
/// successful samples (a lost sample breaks the pair); null when no such pair exists. Thread-safe.
/// </summary>
public sealed class PingStats(TimeSpan window)
{
    private readonly object _gate = new();
    private readonly List<PingSample> _samples = [];

    public PingStats() : this(TimeSpan.FromSeconds(30)) { }

    public void Add(PingSample s)
    {
        lock (_gate) _samples.Add(s);
    }

    public PingSummary Summarize(DateTimeOffset now)
    {
        PingSample[] snap;
        lock (_gate)
        {
            var cutoff = now - window;
            _samples.RemoveAll(x => x.At < cutoff);
            snap = [.. _samples];
        }
        if (snap.Length == 0) return new PingSummary(null, null, 0, 0);

        double sum = 0; int ok = 0;
        double diffSum = 0; int pairs = 0;
        double? prev = null;
        foreach (var s in snap)
        {
            if (s.RttMs is { } r)
            {
                sum += r; ok++;
                if (prev is { } p) { diffSum += Math.Abs(r - p); pairs++; }
                prev = r;
            }
            else prev = null;
        }
        return new PingSummary(
            ok > 0 ? sum / ok : null,
            pairs > 0 ? diffSum / pairs : null,
            (snap.Length - ok) * 100.0 / snap.Length,
            snap.Length);
    }
}
