using System.Text.Json;

namespace HezbClean.Booster.Core.Sessions;

/// <summary>One reading per second while boosting. Pings are null when no reply came back.</summary>
public sealed record SessionSample(double CpuPercent, double RamUsedPercent, double? GatewayMs, double? TargetMs);

public sealed record SessionSummary(
    double CpuAvg, double CpuMax, double RamUsedAvg, double RamUsedMax,
    double? GatewayAvgMs, double? GatewayJitterMs, double? TargetAvgMs, double TargetLossPercent);

/// <summary>Stored session: the summary, the verdicts and a downsampled curve for the charts.</summary>
public sealed record SessionRecord(
    Guid Id, DateTimeOffset Start, DateTimeOffset End, string Title,
    SessionSummary Summary, List<string> Verdicts, List<SessionSample> Samples)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Turns raw samples into a summary and plain-language verdict keys (UI key "Verdict.{Key}").
/// Rules follow spec section 11 as far as the recorded data allows (temperature and GPU load are not recorded yet).
/// </summary>
public static class SessionAnalyzer
{
    public const int MinSamples = 5;
    public const int MinSamplesForLoss = 20;
    public const double LowRamFreePercent = 5;
    public const double WifiCongestedMs = 20;
    public const double WifiJitterMs = 30;
    public const double CpuBoundPercent = 90;

    public static SessionSummary Summarize(IReadOnlyList<SessionSample> samples)
    {
        if (samples.Count == 0) return new SessionSummary(0, 0, 0, 0, null, null, null, 0);

        var gateway = samples.Select(s => s.GatewayMs).Where(v => v is not null).Select(v => v!.Value).ToList();
        var target = samples.Select(s => s.TargetMs).ToList();
        var targetOk = target.Where(v => v is not null).Select(v => v!.Value).ToList();

        double? jitter = null;
        if (gateway.Count > 1)
            jitter = Enumerable.Range(1, gateway.Count - 1).Average(i => Math.Abs(gateway[i] - gateway[i - 1]));

        return new SessionSummary(
            samples.Average(s => s.CpuPercent), samples.Max(s => s.CpuPercent),
            samples.Average(s => s.RamUsedPercent), samples.Max(s => s.RamUsedPercent),
            gateway.Count > 0 ? gateway.Average() : null, jitter,
            targetOk.Count > 0 ? targetOk.Average() : null,
            target.Count(v => v is null) * 100.0 / target.Count);
    }

    public static List<string> Verdicts(IReadOnlyList<SessionSample> samples, SessionSummary summary)
    {
        var verdicts = new List<string>();
        if (samples.Count < MinSamples) return ["TooShort"];

        var lowRamShare = samples.Count(s => 100 - s.RamUsedPercent < LowRamFreePercent) / (double)samples.Count;
        if (lowRamShare >= 0.2) verdicts.Add("LowRam");
        if (summary.CpuAvg >= CpuBoundPercent) verdicts.Add("CpuBound");
        if (summary.GatewayAvgMs is > WifiCongestedMs) verdicts.Add("WifiCongested");
        if (summary.GatewayJitterMs is > WifiJitterMs) verdicts.Add("WifiUnstable");
        // One lost ping in a short session is noise, so loss needs a longer sample.
        if (samples.Count >= MinSamplesForLoss && summary.TargetLossPercent >= 2) verdicts.Add("PacketLoss");
        if (verdicts.Count == 0) verdicts.Add("Healthy");
        return verdicts;
    }

    /// <summary>Keeps at most <paramref name="max"/> samples, evenly spaced, so a long session stores a small curve.</summary>
    public static List<SessionSample> Downsample(IReadOnlyList<SessionSample> samples, int max = 120)
    {
        if (samples.Count <= max) return [.. samples];
        var result = new List<SessionSample>(max);
        for (var i = 0; i < max; i++) result.Add(samples[(int)((long)i * (samples.Count - 1) / (max - 1))]);
        return result;
    }

    public static SessionRecord Build(DateTimeOffset start, DateTimeOffset end, string title, IReadOnlyList<SessionSample> samples)
    {
        var summary = Summarize(samples);
        return new SessionRecord(Guid.NewGuid(), start, end, title, summary, Verdicts(samples, summary), Downsample(samples));
    }
}

/// <summary>JSON file with the latest sessions (spec: 50). Written atomically; a damaged file starts a fresh list.</summary>
public sealed class SessionStore(string path, int max = 50)
{
    private readonly object _gate = new();

    public IReadOnlyList<SessionRecord> Load()
    {
        lock (_gate) return LoadLocked();
    }

    public void Add(SessionRecord record)
    {
        lock (_gate)
        {
            var list = LoadLocked().Prepend(record).OrderByDescending(r => r.Start).Take(max).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(list));
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private List<SessionRecord> LoadLocked()
    {
        try
        {
            if (!File.Exists(path)) return [];
            return JsonSerializer.Deserialize<List<SessionRecord>>(File.ReadAllText(path)) ?? [];
        }
        catch (JsonException)
        {
            File.Move(path, path + ".bak", overwrite: true);
            return [];
        }
    }
}
