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
            if (sameVolume)
            {
                Directory.Move(source, destinationDirectory);
            }
            else
            {
                var robocopy = await RunProcessAsync(
                    "robocopy",
                    $"\"{source}\" \"{destinationDirectory}\" /E /MOVE /R:1 /W:1 /NFL /NDL /NJH /NJS").ConfigureAwait(false);

                if (!robocopy.Success || Directory.Exists(source))
                {
                    return new MoveSummary(false, 0, robocopy.Error ?? "robocopy failed");
                }
            }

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
