using System.IO;
using HezbClean.Core.Scanning;

namespace HezbClean.Core.Cleanup;

public sealed record MoveSummary(bool Success, long BytesMoved, string? Error);

public static class SafeRelocator
{
    public static async Task<MoveSummary> MoveAndJunctionAsync(
        string source,
        string destinationRoot,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!Directory.Exists(source))
            {
                return new MoveSummary(false, 0, "source folder not found");
            }

            var sourceInfo = new DirectoryInfo(source);
            if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return new MoveSummary(false, 0, "source is a junction or reparse point");
            }

            if (SafetyGuards.IsProtectedPath(source))
            {
                return new MoveSummary(false, 0, "protected path");
            }

            var folderName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName))
            {
                return new MoveSummary(false, 0, "cannot relocate a drive root");
            }

            var destinationDirectory = Path.Combine(destinationRoot, $"{folderName}-{ShortHash(source)}");
            if (Directory.Exists(destinationDirectory) || File.Exists(destinationDirectory))
            {
                return new MoveSummary(false, 0, "destination already exists");
            }

            Directory.CreateDirectory(destinationRoot);
            var bytes = FastScanner.Measure(source, cancellationToken).Bytes;

            var sourceDrive = Path.GetPathRoot(source);
            var destinationDrive = Path.GetPathRoot(destinationDirectory);
            var sameVolume = string.Equals(sourceDrive, destinationDrive, StringComparison.OrdinalIgnoreCase);

            // Past this point the data is being moved. Cancelling midway would
            // leave the folder split between both locations or moved without a
            // junction, so the move and the junction always run to completion.
            if (!sameVolume)
            {
                return await RelocateAcrossVolumesAsync(source, destinationDirectory, bytes).ConfigureAwait(false);
            }

            Directory.Move(source, destinationDirectory);

            var junction = await RunProcessAsync(
                "cmd.exe",
                $"/c mklink /J \"{source}\" \"{destinationDirectory}\"").ConfigureAwait(false);

            if (!junction.Success)
            {
                // Data already moved but the source path is now gone: put it
                // back so the user does not lose the folder at its old location.
                var junctionError = "junction creation failed: " + (junction.Error ?? "unknown error");
                try
                {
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
        var copy = await RunProcessAsync(
            "robocopy",
            $"\"{source}\" \"{destination}\" /E /R:1 /W:1 /NFL /NDL /NJH /NJS").ConfigureAwait(false);

        if (!copy.Success)
        {
            var partial = TryDeleteDirectory(destination);
            return new MoveSummary(
                false,
                0,
                $"copy failed, source left unchanged{(partial ? string.Empty : $"; partial copy remains at {destination}")}: {copy.Error ?? "robocopy failed"}");
        }

        long copied;
        try
        {
            copied = FastScanner.Measure(destination, CancellationToken.None).Bytes;
        }
        catch (Exception exception)
        {
            TryDeleteDirectory(destination);
            return new MoveSummary(false, 0, "copy could not be verified, source left unchanged: " + exception.Message);
        }

        if (copied < bytes)
        {
            TryDeleteDirectory(destination);
            return new MoveSummary(false, 0, "copy incomplete, source left unchanged");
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

        var junction = await RunProcessAsync(
            "cmd.exe",
            $"/c mklink /J \"{source}\" \"{destination}\"").ConfigureAwait(false);

        if (!junction.Success)
        {
            var error = "junction creation failed: " + (junction.Error ?? "unknown error");
            try
            {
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
