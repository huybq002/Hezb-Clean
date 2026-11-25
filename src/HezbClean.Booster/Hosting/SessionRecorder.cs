using HezbClean.Booster.Core.Sessions;
using HezbClean.Booster.Platform.Network;

namespace HezbClean.Booster.Hosting;

/// <summary>
/// Samples CPU, RAM and ping once per second while a boost session runs, then stores a summary with verdicts
/// when it ends. Everything stays on this PC.
/// </summary>
public sealed class SessionRecorder(SessionStore store, PingMonitor ping) : IDisposable
{
    private const int MaxSamples = 4 * 60 * 60; // four hours; older seconds are dropped
    private readonly object _gate = new();
    private readonly SystemMetrics _metrics = new();
    private readonly List<SessionSample> _samples = [];
    private Timer? _timer;
    private DateTimeOffset _start;
    private string _title = "";

    public bool IsRecording { get { lock (_gate) return _timer is not null; } }

    /// <summary>Raised on a worker thread after a session was stored.</summary>
    public event Action<SessionRecord>? Saved;

    public void Start(string title)
    {
        lock (_gate)
        {
            if (_timer is not null) return;
            _samples.Clear();
            _start = DateTimeOffset.Now;
            _title = title;
            _metrics.Sample(); // prime the CPU delta
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>Ends the session. Returns the stored record, or null when it was too short to say anything.</summary>
    public SessionRecord? Stop()
    {
        List<SessionSample> samples;
        DateTimeOffset start;
        string title;
        lock (_gate)
        {
            if (_timer is null) return null;
            _timer.Dispose();
            _timer = null;
            samples = [.. _samples];
            start = _start;
            title = _title;
        }

        if (samples.Count < SessionAnalyzer.MinSamples) return null;
        var record = SessionAnalyzer.Build(start, DateTimeOffset.Now, title, samples);
        try
        {
            store.Add(record);
        }
        catch
        {
            return null; // a full disk must not break the boost
        }

        Saved?.Invoke(record);
        return record;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Tick()
    {
        try
        {
            var m = _metrics.Sample();
            var usedPercent = m.TotalMb > 0 ? Math.Clamp((m.TotalMb - m.AvailableMb) / m.TotalMb * 100, 0, 100) : 0;
            var sample = new SessionSample(m.CpuPercent, usedPercent, ping.LastGatewayMs, ping.LastTargetMs);
            lock (_gate)
            {
                if (_timer is null) return;
                if (_samples.Count >= MaxSamples) _samples.RemoveAt(0);
                _samples.Add(sample);
            }
        }
        catch
        {
            // one missed second is fine
        }
    }
}
