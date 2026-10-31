using System.IO;
using System.Runtime.InteropServices;

namespace HezbClean.Core.Scanning;

public sealed record FileEntry(string Name, string FullPath, long Size, bool IsDirectory, bool IsReparsePoint);

public sealed record ScanMeasurement(long Bytes, int Files);

public static class FastScanner
{
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const int FindFirstExLargeFetch = 2;
    private const uint AttributeDirectory = 0x10;
    private const uint AttributeReparsePoint = 0x400;

    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(
        string fileName,
        int infoLevelId,
        out Win32FindData findFileData,
        int searchOp,
        IntPtr searchFilter,
        int additionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(IntPtr findHandle, out Win32FindData findFileData);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr findHandle);

    public static IEnumerable<FileEntry> Enumerate(string directory, CancellationToken cancellationToken)
    {
        var pattern = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "\\*";
        var handle = FindFirstFileExW(pattern, FindExInfoBasic, out var data, FindExSearchNameMatch, IntPtr.Zero, FindFirstExLargeFetch);
        if (handle == InvalidHandle)
        {
            yield break;
        }

        try
        {
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (data.FileName is "." or "..")
                {
                    continue;
                }

                var isDirectory = (data.FileAttributes & AttributeDirectory) != 0;
                var isReparse = (data.FileAttributes & AttributeReparsePoint) != 0;
                var size = ((long)data.FileSizeHigh << 32) + data.FileSizeLow;
                yield return new FileEntry(data.FileName, Path.Combine(directory, data.FileName), size, isDirectory, isReparse);
            }
            while (FindNextFileW(handle, out data));
        }
        finally
        {
            FindClose(handle);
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
}
