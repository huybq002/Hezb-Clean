using System.Diagnostics;
using System.IO;
using HezbClean.Core.Scanning;

namespace HezbClean.Core.Cleanup;

public sealed record MoveSummary(bool Success, long BytesMoved, string? Error);

public static class SafeRelocator
{
    public static MoveSummary MoveAndJunction(string source, string destinationRoot, CancellationToken cancellationToken)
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

            if (sameVolume)
            {
                Directory.Move(source, destinationDirectory);
            }
            else
            {
                var robocopy = RunProcess(
                    "robocopy",
                    $"\"{source}\" \"{destinationDirectory}\" /E /MOVE /R:1 /W:1 /NFL /NDL /NJH /NJS",
                    cancellationToken);

                if (!robocopy.Success || Directory.Exists(source))
                {
                    return new MoveSummary(false, 0, robocopy.Error ?? "robocopy failed");
                }
            }

            var junction = RunProcess(
                "cmd.exe",
                $"/c mklink /J \"{source}\" \"{destinationDirectory}\"",
                cancellationToken);

            if (!junction.Success)
            {
                return new MoveSummary(false, 0, "junction creation failed: " + (junction.Error ?? "unknown error"));
            }

            return new MoveSummary(true, bytes, null);
        }
        catch (Exception exception)
        {
            return new MoveSummary(false, 0, exception.Message);
        }
    }

    private static (bool Success, string? Error) RunProcess(string fileName, string arguments, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            while (!process.WaitForExit(500))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var error = stderrTask.Result + stdoutTask.Result;
            var succeeded = fileName.Equals("robocopy", StringComparison.OrdinalIgnoreCase)
                ? process.ExitCode < 8
                : process.ExitCode == 0;

            return (succeeded, string.IsNullOrWhiteSpace(error) ? null : error.Trim());
        }
        catch (Exception exception)
        {
            return (false, exception.Message);
        }
    }

    private static string ShortHash(string value)
    {
        var hash = value.GetHashCode(StringComparison.OrdinalIgnoreCase);
        return (hash & 0xFFFFF).ToString("x5");
    }
}
