namespace HezbClean.Booster.Core.Memory;

/// <summary>
/// Decides when the standby list should be purged. Free = free + zeroed pages.
/// Purge when Free &lt; 1 GB and Standby &gt; 1 GB (strict; 1 GB = 1024^3 bytes),
/// at most once per 60 s (exactly 60 s after the last purge is allowed). Thread-safe.
/// </summary>
public sealed class StandbyPurgePolicy(TimeProvider time)
{
    private const long OneGb = 1024L * 1024 * 1024;
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private DateTimeOffset? _lastPurge;

    public bool ShouldPurge(long freeBytes, long standbyBytes)
    {
        if (!(freeBytes < OneGb && standbyBytes > OneGb)) return false;
        lock (_gate)
        {
            return _lastPurge is null || time.GetUtcNow() - _lastPurge.Value >= MinInterval;
        }
    }

    public void RecordPurge()
    {
        lock (_gate) _lastPurge = time.GetUtcNow();
    }
}
