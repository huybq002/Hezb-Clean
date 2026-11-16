using System.IO;

namespace HezbClean.Core.LinkGuard;

/// <summary>
/// Refreshes the offline blocklists on demand without hammering the network:
/// at most one attempt per hour (a marker file records the last attempt, so a
/// failed download is not retried on every link click), and only one process
/// at a time (several link clicks can start several launchers at once).
/// </summary>
public static class BlocklistRefresher
{
    private const string MutexName = @"Local\HezbClean.BlocklistRefresh";
    private const string MarkerName = ".last-attempt";

    public static readonly TimeSpan RetryAfterAttempt = TimeSpan.FromHours(1);

    /// <summary>True when the lists are older than <paramref name="maxAge"/> and no attempt was made recently.</summary>
    public static bool IsDue(Blocklist current, TimeSpan maxAge) => IsDue(current, maxAge, Blocklist.Folder);

    public static bool IsDue(Blocklist current, TimeSpan maxAge, string folder)
        => current.IsStale(maxAge) && !RecentlyAttempted(folder);

    /// <summary>
    /// Blocking refresh for short-lived processes. Returns true when at least
    /// one list was downloaded. Never throws.
    /// </summary>
    public static bool RefreshIfDue(Blocklist current, TimeSpan maxAge, TimeSpan timeout)
    {
        var folder = Blocklist.Folder;
        if (!IsDue(current, maxAge, folder))
        {
            return false;
        }

        Mutex? mutex = null;
        var acquired = false;
        try
        {
            mutex = new Mutex(false, MutexName);
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // a previous holder was killed mid-refresh; we own the mutex now
                acquired = true;
            }

            // Another process may have finished an attempt while we waited.
            if (!acquired || RecentlyAttempted(folder))
            {
                return false;
            }

            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, MarkerName), DateTime.UtcNow.ToString("O"));

            using var client = Blocklist.CreateHttpClient();
            using var cancellation = new CancellationTokenSource(timeout);
            var (updated, _) = Task.Run(() => Blocklist.UpdateAsync(client, cancellation.Token))
                .GetAwaiter()
                .GetResult();
            return updated > 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    mutex!.ReleaseMutex();
                }
                catch
                {
                    // not owned any more: nothing to release
                }
            }

            mutex?.Dispose();
        }
    }

    private static bool RecentlyAttempted(string folder)
    {
        try
        {
            var marker = Path.Combine(folder, MarkerName);
            return File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < RetryAfterAttempt;
        }
        catch
        {
            return false;
        }
    }
}
