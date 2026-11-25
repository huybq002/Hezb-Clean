using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using HezbClean.Booster.Core.Tweaks;

namespace HezbClean.Booster.Core.Journal;

/// <summary>
/// Crash-safe journal stored as JSON Lines (one <see cref="JournalEntry"/> per line).
/// Every mutation rewrites the whole file atomically: temp file + Flush(true) + File.Move(overwrite).
/// A damaged file is quarantined as journal.corrupt-&lt;UTC yyyyMMddHHmmssfff&gt;.json and the
/// parsable lines are recovered and re-persisted.
/// </summary>
public sealed class FileJournal : IJournal
{
    // One gate per full path so separate instances on the same file also serialize.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    private const int ReadAttempts = 5;
    private const int RetryDelayMs = 50;

    private readonly string _path;
    private readonly SemaphoreSlim _gate;

    public FileJournal(string path)
    {
        _path = Path.GetFullPath(path);
        _gate = Gates.GetOrAdd(_path, _ => new SemaphoreSlim(1, 1));
    }

    public async Task<Guid> AddPendingAsync(TweakSnapshot snap, TweakScope scope, Guid? gameId)
    {
        var entry = new JournalEntry(Guid.NewGuid(), snap.TweakId, scope, snap,
            JournalState.Pending, DateTimeOffset.UtcNow, gameId);
        await MutateAsync(list => list.Add(entry));
        return entry.EntryId;
    }

    public Task MarkAppliedAsync(Guid entryId) => MutateAsync(list =>
    {
        var i = list.FindIndex(e => e.EntryId == entryId);
        if (i >= 0) list[i] = list[i] with { State = JournalState.Applied };
    });

    public Task RemoveAsync(Guid entryId) => MutateAsync(list => list.RemoveAll(e => e.EntryId == entryId));

    public async Task<IReadOnlyList<JournalEntry>> ReadAllAsync()
    {
        await _gate.WaitAsync();
        try { return await ReadLockedAsync(); }
        finally { _gate.Release(); }
    }

    private async Task MutateAsync(Action<List<JournalEntry>> change)
    {
        await _gate.WaitAsync();
        try
        {
            var list = await ReadLockedAsync();
            change(list);
            WriteLocked(list);
        }
        finally { _gate.Release(); }
    }

    private async Task<List<JournalEntry>> ReadLockedAsync()
    {
        if (!File.Exists(_path)) return [];

        var entries = new List<JournalEntry>();
        var damaged = false;
        // IO faults (AV/backup lock) are transient: bounded retry, then throw. Never return []
        // for an unreadable file, or a later write would overwrite the intact journal.
        string[] lines;
        for (var attempt = 1; ; attempt++)
        {
            try { lines = File.ReadAllLines(_path, Encoding.UTF8); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= ReadAttempts) throw;
                await Task.Delay(RetryDelayMs);
            }
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var e = JsonSerializer.Deserialize(line, JournalJsonContext.Default.JournalEntry);
                if (e is null || e.Snapshot is null || e.TweakId is null) damaged = true;
                else entries.Add(e);
            }
            catch (JsonException) { damaged = true; }
        }

        if (damaged)
        {
            // Evidence first (copy), then recovered entries replace journal.json atomically,
            // so journal.json is never absent and valid entries are never only in the copy.
            Quarantine();
            WriteLocked(entries);
        }
        return entries;
    }

    private void Quarantine()
    {
        var dir = Path.GetDirectoryName(_path)!;
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var target = Path.Combine(dir, $"journal.corrupt-{stamp}.json");
        for (var n = 1; File.Exists(target); n++)
            target = Path.Combine(dir, $"journal.corrupt-{stamp}-{n}.json");
        File.Copy(_path, target);
    }

    private void WriteLocked(List<JournalEntry> entries)
    {
        var dir = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var sb = new StringBuilder();
                foreach (var e in entries)
                    sb.Append(JsonSerializer.Serialize(e, JournalJsonContext.Default.JournalEntry)).Append('\n');
                var bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
