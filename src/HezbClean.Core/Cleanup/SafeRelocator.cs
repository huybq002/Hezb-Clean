using System.Diagnostics;
using System.IO;
using HezbClean.Core.Scanning;

namespace HezbClean.Core.Cleanup;

public sealed record MoveSummary(bool Success, long BytesMoved, string? Error);

/// <summary>
/// Moves a folder to another location and leaves a directory junction at the
/// old path so programs keep working. Every step is checked: unsafe sources are
/// refused up front, the copy is verified file by file, the junction is verified
/// before the old data is removed, and any failure restores the original folder.
/// </summary>
public static class SafeRelocator
{
    // Folders that must never be relocated: the OS and installed programs
    // expect real directories, and Windows protects the rest.
    private static readonly string[] BlockedRootNames =
    {
        "System Volume Information", "$RECYCLE.BIN", "Recovery", "Windows",
        "Program Files", "Program Files (x86)", "ProgramData", "Users", "Boot",
        "$WinREAgent", "$SysReset", "$Windows.~BT", "$Windows.~WS", "PerfLogs",
        "Documents and Settings", "MSOCache"
    };

    public static async Task<MoveSummary> MoveAndJunctionAsync(
        string source,
        string destinationRoot,
        CancellationToken cancellationToken)
    {
        try
        {
            var sourceError = CheckSource(source);
            if (sourceError is not null)
            {
                return new MoveSummary(false, 0, sourceError);
            }

            source = source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var folderName = Path.GetFileName(source);
            var destinationDirectory = Path.Combine(destinationRoot, $"{folderName}-{ShortHash(source)}");

            var destinationError = CheckDestination(source, destinationRoot, destinationDirectory);
            if (destinationError is not null)
            {
                return new MoveSummary(false, 0, destinationError);
            }

            var running = FindProcessesUsing(source);
            if (running.Count > 0)
            {
                return new MoveSummary(
                    false,
                    0,
                    "close these programs first, they run from this folder: " + string.Join(", ", running));
            }

            var reparse = FindReparsePoint(source);
            if (reparse is not null)
            {
                return new MoveSummary(false, 0, "folder contains a junction or symbolic link, not moved: " + reparse);
            }

            Directory.CreateDirectory(destinationRoot);
            var bytes = FastScanner.Measure(source, cancellationToken).Bytes;

            var sameVolume = string.Equals(
                Path.GetPathRoot(source),
                Path.GetPathRoot(destinationDirectory),
                StringComparison.OrdinalIgnoreCase);

            // Past this point the data is being moved. Cancelling midway would
            // leave the folder split between both locations or moved without a
            // junction, so the move and the junction always run to completion.
            if (!sameVolume)
            {
                var free = FreeBytes(destinationRoot);
                var needed = bytes + Math.Max(bytes / 20, 64L * 1024 * 1024);
                if (free >= 0 && free < needed)
                {
                    return new MoveSummary(false, 0, "not enough free space on the destination drive");
                }

                return await RelocateAcrossVolumesAsync(source, destinationDirectory, bytes).ConfigureAwait(false);
            }

            Directory.Move(source, destinationDirectory);

            var junctionError = await CreateAndVerifyJunctionAsync(source, destinationDirectory).ConfigureAwait(false);
            if (junctionError is not null)
            {
                // Data already moved but the source path is not a working link:
                // put it back so the app keeps its original folder.
                try
                {
                    RemoveJunction(source);
                    if (!Directory.Exists(source))
                    {
                        Directory.Move(destinationDirectory, source);
                        return new MoveSummary(false, 0, junctionError + " (move rolled back)");
                    }
                }
                catch (Exception rollbackException)
                {
                    return new MoveSummary(
                        false,
                        0,
                        $"{junctionError}; rollback failed, data is at {destinationDirectory}: {rollbackException.Message}");
                }

                return new MoveSummary(false, 0, junctionError);
            }

            return new MoveSummary(true, bytes, null);
        }
        catch (Exception exception)
        {
            return new MoveSummary(false, 0, exception.Message);
        }
    }

    /// <summary>
    /// Copy first, verify, then swap: the source is only touched once a complete
    /// copy exists, so any failure leaves the original folder intact.
    /// </summary>
    internal static async Task<MoveSummary> RelocateAcrossVolumesAsync(string source, string destination, long bytes)
    {
        // DATS: data, attributes, timestamps and ACLs; DCOPY:DAT keeps folder
        // attributes/timestamps. Owner/auditing (O/U) need elevation and are skipped.
        var copy = await RunProcessAsync(
            "robocopy",
            $"\"{source}\" \"{destination}\" /E /COPY:DATS /DCOPY:DAT /R:1 /W:1 /NFL /NDL /NJH /NJS").ConfigureAwait(false);

        if (!copy.Success)
        {
            // Without enough privilege Windows refuses to write the ACLs. Retry without
            // them: the copy then inherits the destination folder's permissions.
            TryDeleteDirectory(destination);
            copy = await RunProcessAsync(
                "robocopy",
                $"\"{source}\" \"{destination}\" /E /COPY:DAT /DCOPY:DAT /R:1 /W:1 /NFL /NDL /NJH /NJS").ConfigureAwait(false);
        }

        if (!copy.Success)
        {
            var partial = TryDeleteDirectory(destination);
            return new MoveSummary(
                false,
                0,
                $"copy failed, source left unchanged{(partial ? string.Empty : $"; partial copy remains at {destination}")}: {copy.Error ?? "robocopy failed"}");
        }

        var verifyError = VerifyCopy(source, destination, bytes);
        if (verifyError is not null)
        {
            TryDeleteDirectory(destination);
            return new MoveSummary(false, 0, verifyError + ", source left unchanged");
        }

        // Renaming the source is atomic and fails (leaving it intact) when files
        // are locked; only then is the junction created and the old data removed.
        var backup = source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".hezb-old";
        try
        {
            if (Directory.Exists(backup) || File.Exists(backup))
            {
                TryDeleteDirectory(destination);
                return new MoveSummary(false, 0, "leftover backup folder exists: " + backup);
            }

            Directory.Move(source, backup);
        }
        catch (Exception exception)
        {
            TryDeleteDirectory(destination);
            return new MoveSummary(false, 0, "source is in use, left unchanged: " + exception.Message);
        }

        var error = await CreateAndVerifyJunctionAsync(source, destination).ConfigureAwait(false);
        if (error is not null)
        {
            try
            {
                RemoveJunction(source);
                if (!Directory.Exists(source))
                {
                    Directory.Move(backup, source);
                    TryDeleteDirectory(destination);
                    return new MoveSummary(false, 0, error + " (move rolled back)");
                }
            }
            catch (Exception rollbackException)
            {
                return new MoveSummary(false, 0, $"{error}; rollback failed, data is at {backup} and {destination}: {rollbackException.Message}");
            }

            return new MoveSummary(false, 0, error);
        }

        var cleaned = TryDeleteDirectory(backup);
        return new MoveSummary(true, bytes, cleaned ? null : $"moved, but old copy remains at {backup}");
    }

    private static string? CheckSource(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source))
        {
            return "source folder not found";
        }

        if ((new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return "source is a junction or reparse point";
        }

        if (SafetyGuards.IsProtectedPath(source))
        {
            return "protected path";
        }

        var full = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(Path.GetFileName(full)) || string.IsNullOrWhiteSpace(root))
        {
            return "cannot relocate a drive root";
        }

        // Top-level system folders, and anything inside Windows / Program Files / ProgramData.
        var parent = Path.GetDirectoryName(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(parent, root, StringComparison.OrdinalIgnoreCase) &&
            BlockedRootNames.Contains(Path.GetFileName(full), StringComparer.OrdinalIgnoreCase))
        {
            return "system folder, not moved";
        }

        foreach (var special in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData
                 })
        {
            var folder = Environment.GetFolderPath(special);
            if (!string.IsNullOrWhiteSpace(folder) && SafetyGuards.IsUnder(full, folder))
            {
                return "folder belongs to Windows or installed programs, not moved";
            }
        }

        // Junctions only exist on NTFS (ReFS lacks them on older builds).
        try
        {
            if (!string.Equals(new DriveInfo(root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                return "source drive is not NTFS, junctions are not supported";
            }
        }
        catch
        {
            return "cannot read the source drive";
        }

        return null;
    }

    private static string? CheckDestination(string source, string destinationRoot, string destinationDirectory)
    {
        if (string.IsNullOrWhiteSpace(destinationRoot))
        {
            return "no destination";
        }

        if (SafetyGuards.IsUnder(destinationRoot, source) ||
            string.Equals(Path.GetFullPath(destinationRoot).TrimEnd('\\', '/'), source, StringComparison.OrdinalIgnoreCase))
        {
            return "destination is inside the folder being moved";
        }

        if (Directory.Exists(destinationDirectory) || File.Exists(destinationDirectory))
        {
            return "destination already exists";
        }

        try
        {
            // Junction targets must be on a local, fixed volume: a network, removable or
            // optical drive can disappear and would leave the old path broken.
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destinationRoot))!);
            if (drive.DriveType != DriveType.Fixed)
            {
                return "destination must be on a fixed local drive";
            }
        }
        catch
        {
            return "cannot read the destination drive";
        }

        return null;
    }

    private static long FreeBytes(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Names of running programs whose executable lives inside the folder.</summary>
    internal static IReadOnlyList<string> FindProcessesUsing(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is not null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    names.Add(process.ProcessName);
                }
            }
            catch
            {
                // protected or exited process: its path is not readable, skip it
            }
            finally
            {
                process.Dispose();
            }
        }

        return names.ToList();
    }

    /// <summary>First junction/symlink found anywhere inside the folder, or null.</summary>
    internal static string? FindReparsePoint(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return entry.FullName;
                }

                if (entry is DirectoryInfo)
                {
                    pending.Push(entry.FullName);
                }
            }
        }

        return null;
    }

    /// <summary>Every file (relative path, size) and directory under the root, hidden/system included.</summary>
    private static (Dictionary<string, long> Files, HashSet<string> Directories) BuildManifest(string root)
    {
        var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };

        var prefixLength = Path.GetFullPath(root).TrimEnd('\\', '/').Length + 1;
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
        {
            var relative = entry.FullName[prefixLength..];
            if (entry is FileInfo file)
            {
                files[relative] = file.Length;
            }
            else
            {
                directories.Add(relative);
            }
        }

        return (files, directories);
    }

    /// <summary>Null when the copy matches the source file for file and folder for folder.</summary>
    private static string? VerifyCopy(string source, string destination, long bytes)
    {
        try
        {
            var (sourceFiles, sourceDirectories) = BuildManifest(source);
            var (copyFiles, copyDirectories) = BuildManifest(destination);

            if (copyFiles.Values.Sum() < bytes)
            {
                return "copy incomplete";
            }

            foreach (var (path, length) in sourceFiles)
            {
                if (!copyFiles.TryGetValue(path, out var copiedLength))
                {
                    return "copy is missing file " + path;
                }

                if (copiedLength != length)
                {
                    return "copy differs for file " + path;
                }
            }

            foreach (var directory in sourceDirectories)
            {
                if (!copyDirectories.Contains(directory))
                {
                    return "copy is missing folder " + directory;
                }
            }

            return null;
        }
        catch (Exception exception)
        {
            return "copy could not be verified: " + exception.Message;
        }
    }

    /// <summary>Creates the junction and checks it resolves to the new location. Null on success.</summary>
    private static async Task<string?> CreateAndVerifyJunctionAsync(string link, string target)
    {
        var junction = await RunProcessAsync(
            "cmd.exe",
            $"/c mklink /J \"{link}\" \"{target}\"").ConfigureAwait(false);

        if (!junction.Success)
        {
            return "junction creation failed: " + (junction.Error ?? "unknown error");
        }

        try
        {
            var info = new DirectoryInfo(link);
            var resolved = info.LinkTarget?.TrimEnd('\\', '/');
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0 ||
                !string.Equals(resolved, target.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                return "junction does not point to the new location";
            }

            // The old path must list the same top-level entries as the new one.
            var viaLink = Directory.EnumerateFileSystemEntries(link).Count();
            var direct = Directory.EnumerateFileSystemEntries(target).Count();
            if (viaLink != direct)
            {
                return "junction does not show the moved files";
            }
        }
        catch (Exception exception)
        {
            return "junction could not be verified: " + exception.Message;
        }

        return null;
    }

    /// <summary>Removes a junction without touching its target. No-op for a real folder.</summary>
    private static void RemoveJunction(string path)
    {
        if (Directory.Exists(path) &&
            (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(path, false);
        }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(bool Success, string? Error)> RunProcessAsync(string fileName, string arguments)
    {
        try
        {
            var (exitCode, stdout, stderr) = await ProcessTools
                .RunCapturedAsync(fileName, arguments, CancellationToken.None)
                .ConfigureAwait(false);

            var error = stderr + stdout;
            var succeeded = fileName.Equals("robocopy", StringComparison.OrdinalIgnoreCase)
                ? exitCode < 8
                : exitCode == 0;

            return (succeeded, string.IsNullOrWhiteSpace(error) ? null : error.Trim());
        }
        catch (Exception exception)
        {
            return (false, exception.Message);
        }
    }

    /// <summary>
    /// Stable 20-bit FNV-1a hash of the case-folded source path, so the same
    /// source always maps to the same destination folder name across runs
    /// (string.GetHashCode is randomized per process).
    /// </summary>
    private static string ShortHash(string value)
    {
        var hash = 2166136261u;
        foreach (var character in value.ToUpperInvariant())
        {
            hash = (hash ^ character) * 16777619u;
        }

        return (hash & 0xFFFFF).ToString("x5");
    }
}
