using System.IO;
using System.IO.Enumeration;

namespace HezbClean.Core.Scanning;

public sealed record FileEntry(
    string Name,
    string FullPath,
    long Size,
    bool IsDirectory,
    bool IsReparsePoint,
    bool IsReadOnly = false);

public sealed record ScanMeasurement(long Bytes, int Files);

public static class FastScanner
{
    // FileSystemEnumerable handles long paths (> MAX_PATH) natively and only
    // allocates the strings the transform asks for. Hidden/system entries must
    // be included: caches and temp folders are full of them.
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024
    };

    public static IEnumerable<FileEntry> Enumerate(string directory, CancellationToken cancellationToken)
    {
        IEnumerator<FileEntry>? enumerator = null;
        try
        {
            enumerator = new FileSystemEnumerable<FileEntry>(directory, ToEntry, Options).GetEnumerator();
        }
        catch
        {
            // missing, inaccessible or invalid directory: nothing to enumerate
        }

        if (enumerator is null)
        {
            yield break;
        }

        using (enumerator)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool hasNext;
                try
                {
                    hasNext = enumerator.MoveNext();
                }
                catch
                {
                    // directory vanished or became unreadable mid-enumeration
                    yield break;
                }

                if (!hasNext)
                {
                    yield break;
                }

                yield return enumerator.Current;
            }
        }
    }

    public static ScanMeasurement Measure(string path, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            try
            {
                return new ScanMeasurement(new FileInfo(path).Length, 1);
            }
            catch
            {
                return new ScanMeasurement(0, 0);
            }
        }

        if (!Directory.Exists(path))
        {
            return new ScanMeasurement(0, 0);
        }

        long totalBytes = 0;
        var files = 0;
        var stack = new Stack<string>();
        stack.Push(path);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = stack.Pop();
            foreach (var entry in Enumerate(directory, cancellationToken))
            {
                if (entry.IsReparsePoint)
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    stack.Push(entry.FullPath);
                }
                else
                {
                    totalBytes += entry.Size;
                    files++;
                }
            }
        }

        return new ScanMeasurement(totalBytes, files);
    }

    /// <summary>
    /// Measures many items with bounded parallelism. <paramref name="onMeasured"/>
    /// runs on worker threads, concurrently; callers synchronize their own state.
    /// </summary>
    public static Task MeasureAllAsync<T>(
        IEnumerable<T> items,
        int parallelism,
        Func<T, CancellationToken, ScanMeasurement> measure,
        Action<T, ScanMeasurement> onMeasured,
        CancellationToken cancellationToken)
    {
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, parallelism),
            CancellationToken = cancellationToken
        };

        return Parallel.ForEachAsync(items, options, (item, token) =>
        {
            onMeasured(item, measure(item, token));
            return ValueTask.CompletedTask;
        });
    }

    private static FileEntry ToEntry(ref FileSystemEntry entry)
    {
        var attributes = entry.Attributes;
        return new FileEntry(
            entry.FileName.ToString(),
            entry.ToFullPath(),
            entry.Length,
            entry.IsDirectory,
            (attributes & FileAttributes.ReparsePoint) != 0,
            (attributes & FileAttributes.ReadOnly) != 0);
    }
}
