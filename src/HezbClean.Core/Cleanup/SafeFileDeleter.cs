using System.IO;

namespace HezbClean.Core.Cleanup;

using HezbClean.Core.Scanning;

public sealed record DeleteSummary(long BytesFreed, int FilesDeleted, int FilesSkipped, int DirectoriesDeleted);

public static class SafeFileDeleter
{
    public static DeleteSummary DeleteContents(
        string root,
        IReadOnlyCollection<string> excludeNames,
        CancellationToken cancellationToken)
    {
        if (File.Exists(root))
        {
            try
            {
                var length = new FileInfo(root).Length;
                File.SetAttributes(root, FileAttributes.Normal);
                File.Delete(root);
                return new DeleteSummary(length, 1, 0, 0);
            }
            catch
            {
                return new DeleteSummary(0, 0, 1, 0);
            }
        }

        if (!Directory.Exists(root))
        {
            return new DeleteSummary(0, 0, 0, 0);
        }

        var rootInfo = new DirectoryInfo(root);
        if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return new DeleteSummary(0, 0, 0, 0);
        }

        var excludes = new HashSet<string>(excludeNames, StringComparer.OrdinalIgnoreCase);
        var directories = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);

        long bytesFreed = 0;
        var filesDeleted = 0;
        var filesSkipped = 0;

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = stack.Pop();
            directories.Add(directory);

            foreach (var entry in FastScanner.Enumerate(directory, cancellationToken))
            {
                if (entry.IsReparsePoint || excludes.Contains(entry.Name))
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    stack.Push(entry.FullPath);
                    continue;
                }

                try
                {
                    // Only read-only blocks File.Delete; skip the extra syscall otherwise.
                    if (entry.IsReadOnly)
                    {
                        File.SetAttributes(entry.FullPath, FileAttributes.Normal);
                    }

                    File.Delete(entry.FullPath);
                    bytesFreed += entry.Size;
                    filesDeleted++;
                }
                catch (UnauthorizedAccessException)
                {
                    filesSkipped++;
                }
                catch (IOException)
                {
                    filesSkipped++;
                }
            }
        }

        var directoriesDeleted = 0;
        for (var index = directories.Count - 1; index >= 0; index--)
        {
            var directory = directories[index];
            if (string.Equals(directory, root, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                Directory.Delete(directory, false);
                directoriesDeleted++;
            }
            catch
            {
                // inspectable or non-empty directory, keep it
            }
        }

        return new DeleteSummary(bytesFreed, filesDeleted, filesSkipped, directoriesDeleted);
    }
}
