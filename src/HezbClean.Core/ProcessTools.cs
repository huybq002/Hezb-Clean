using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HezbClean.Core;

/// <summary>
/// Shared helpers for running child processes and probing running ones.
/// </summary>
public static class ProcessTools
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, char[] exeName, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Runs a process with redirected output and waits for it without blocking a
    /// thread. Cancellation throws <see cref="OperationCanceledException"/>; the
    /// process is killed first only when <paramref name="killOnCancel"/> is set.
    /// </summary>
    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunCapturedAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken,
        bool killOnCancel = false)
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

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (killOnCancel)
        {
            TryKill(process);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// Returns the executable path of a process using
    /// PROCESS_QUERY_LIMITED_INFORMATION. Much cheaper than
    /// <see cref="Process.MainModule"/> (no module enumeration) and works for
    /// more processes. Returns null when the process cannot be queried.
    /// </summary>
    public static string? TryGetImagePath(Process process)
    {
        int id;
        try
        {
            id = process.Id;
        }
        catch
        {
            return null;
        }

        var handle = OpenProcess(ProcessQueryLimitedInformation, false, id);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var size = buffer.Length;
            if (QueryFullProcessImageNameW(handle, 0, buffer, ref size))
            {
                return new string(buffer, 0, size);
            }

            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
            {
                return null;
            }

            buffer = new char[32767];
            size = buffer.Length;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size)
                ? new string(buffer, 0, size)
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// Reads a whole output stream and reports percentages as they appear
    /// (DISM redraws "[====  65.0% ====]" with carriage returns, so nothing is
    /// readable line by line until it ends). Reports only whole-percent steps and 100%.
    /// </summary>
    public static async Task<string> ReadAllReportingPercentAsync(TextReader reader, Action<double> onPercent)
    {
        var all = new System.Text.StringBuilder();
        var number = new System.Text.StringBuilder();
        var buffer = new char[512];
        var last = -1d;
        int read;

        while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
        {
            all.Append(buffer, 0, read);
            for (var index = 0; index < read; index++)
            {
                var character = buffer[index];
                if (char.IsAsciiDigit(character) || (character == '.' && number.Length > 0))
                {
                    number.Append(character);
                    continue;
                }

                if (character == '%' && number.Length > 0 &&
                    double.TryParse(number.ToString(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var percent) &&
                    percent is >= 0 and <= 100 &&
                    (last < 0 || percent >= last + 1 || (percent >= 100 && last < 100)))
                {
                    last = percent;
                    onPercent(percent);
                }

                number.Clear();
            }
        }

        return all.ToString();
    }

    public enum WaitOutcome
    {
        Exited,
        Cancelled,
        TimedOut
    }

    /// <summary>
    /// Waits for a process to finish. Polls for a cancel-signal file (the app's way to
    /// stop an elevated helper it cannot terminate) and, only when a limit is given,
    /// for a timeout. With no limit it waits as long as the process runs.
    /// </summary>
    public static WaitOutcome WaitForExitOrSignal(
        Process process,
        string? cancelFile,
        TimeSpan? limit,
        TimeSpan? pollInterval = null)
    {
        var poll = (int)(pollInterval ?? TimeSpan.FromMilliseconds(500)).TotalMilliseconds;
        var waited = Stopwatch.StartNew();

        // WaitForExit(int) does not wait for redirected output to close.
        while (!process.WaitForExit(poll))
        {
            if (!string.IsNullOrEmpty(cancelFile) && System.IO.File.Exists(cancelFile))
            {
                return WaitOutcome.Cancelled;
            }

            if (limit is { } max && waited.Elapsed > max)
            {
                return WaitOutcome.TimedOut;
            }
        }

        return WaitOutcome.Exited;
    }

    public static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // already gone or not ours to kill
        }
    }

    public static void DisposeAll(IEnumerable<Process> processes)
    {
        foreach (var process in processes)
        {
            process.Dispose();
        }
    }
}
