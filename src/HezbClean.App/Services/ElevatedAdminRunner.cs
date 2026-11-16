namespace HezbClean.App.Services;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using HezbClean.Core.Admin;

public sealed class ElevatedAdminRunner : IAdminActionRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<AdminJobResult> RunAsync(
        AdminJob job,
        CancellationToken cancellationToken,
        IProgress<AdminOperationProgress>? progress = null)
    {
        AppPaths.EnsureCreated();
        var jobsDirectory = Path.Combine(AppPaths.Root, "jobs");
        Directory.CreateDirectory(jobsDirectory);

        var jobPath = Path.Combine(jobsDirectory, $"{job.JobId}.job.json");
        var resultPath = Path.Combine(jobsDirectory, $"{job.JobId}.result.json");
        var progressPath = AdminProgressFile.PathFor(jobPath);
        var cancelPath = AdminProgressFile.CancelPathFor(jobPath);
        PruneOldJobFiles(jobsDirectory);

        try
        {
            if (File.Exists(resultPath))
            {
                File.Delete(resultPath);
            }

            if (File.Exists(progressPath))
            {
                File.Delete(progressPath);
            }

            if (File.Exists(cancelPath))
            {
                File.Delete(cancelPath);
            }
        }
        catch (Exception exception)
        {
            return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(),
                "could not remove stale helper result: " + exception.Message);
        }

        await File.WriteAllTextAsync(jobPath, JsonSerializer.Serialize(job, JsonOptions), cancellationToken)
            .ConfigureAwait(false);

        var helperPath = Path.Combine(AppContext.BaseDirectory, "HezbClean.Elevated.exe");
        if (!File.Exists(helperPath))
        {
            return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "admin helper not found");
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = helperPath,
                    // ShellExecute elevation does not inherit process-level
                    // environment variables, so pass the data root explicitly.
                    Arguments = $"\"{jobPath}\" --root \"{AppPaths.Root}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                }
            };

            process.Start();

            // Operations run sequentially. Budget the sum, not the longest step;
            // leave room for each helper pipe drain and writing the result file.
            // A job with any run-to-completion operation has no overall deadline either.
            var unlimited = job.Operations.Any(request => request.TimeoutMinutes == AdminOperationRequest.NoTimeLimit);
            var budgetMinutes = job.Operations.Sum(request => (long)Math.Max(1,
                request.TimeoutMinutes ?? (request.Operation switch
                {
                    AdminOperation.PowerCfgHibernateOff => 2,
                    AdminOperation.DismAnalyze => 15,
                    AdminOperation.DismCleanup => 45,
                    _ => 20
                })));
            var helperDeadline = unlimited
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromMinutes(Math.Min(budgetMinutes, 57_000))
                  + TimeSpan.FromSeconds(20 * (long)job.Operations.Count + 30);

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(helperDeadline);

                // Wait for the helper while relaying its progress file: the operations
                // run hidden (DISM has no window), so this is the only sign of life.
                var reported = 0;
                void Relay()
                {
                    if (progress is null)
                    {
                        return;
                    }

                    var lines = AdminProgressFile.ReadCompleteLines(progressPath);
                    for (; reported < lines.Count; reported++)
                    {
                        if (AdminProgressFile.ParseLine(lines[reported]) is { } update)
                        {
                            progress.Report(update);
                        }
                    }
                }

                var exited = process.WaitForExitAsync(timeoutCts.Token);
                using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(700));
                while (!exited.IsCompleted)
                {
                    await Task.WhenAny(exited, ticker.WaitForNextTickAsync(timeoutCts.Token).AsTask()).ConfigureAwait(false);
                    Relay();
                }

                await exited.ConfigureAwait(false);
                Relay();
            }
            catch (OperationCanceledException)
            {
                // Cancellation and timeout both stop the elevated helper. This process is
                // not elevated and cannot terminate it, so ask it to stop: the helper
                // watches the cancel file and kills its own DISM/cleanmgr children.
                try
                {
                    File.WriteAllText(cancelPath, string.Empty);
                }
                catch
                {
                    // fall through to the kill attempt below
                }

                try
                {
                    if (!process.HasExited)
                    {
                        using var reapingCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                        await process.WaitForExitAsync(reapingCts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or OperationCanceledException)
                {
                    // The helper may be slow to react; the kill below is the last resort.
                }

                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // Not allowed to kill an elevated process: the helper stops on its own.
                }

                cancellationToken.ThrowIfCancellationRequested();
                return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(),
                    $"admin helper timed out after {helperDeadline.TotalMinutes:0.#} minutes");
            }

            if (!File.Exists(resultPath))
            {
                return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(),
                    $"admin helper exited with code {process.ExitCode} without producing a result");
            }
        }
        catch (Win32Exception exception)
        {
            return new AdminJobResult(
                job.JobId,
                false,
                Array.Empty<AdminOperationResult>(),
                "UAC cancelled: " + exception.Message);
        }

        if (File.Exists(resultPath))
        {
            try
            {
                var text = await File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "helper produced an empty result");
                }

                return JsonSerializer.Deserialize<AdminJobResult>(text)
                       ?? new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "empty result");
            }
            catch (Exception exception)
            {
                return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "invalid result file: " + exception.Message);
            }
        }

        return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "helper produced no result");
    }

    /// <summary>Job, result, progress and cancel files are only needed while a job runs.</summary>
    private static void PruneOldJobFiles(string directory)
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-14);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var isJobFile = file.EndsWith(".job.json", StringComparison.OrdinalIgnoreCase) ||
                                file.EndsWith(".result.json", StringComparison.OrdinalIgnoreCase) ||
                                file.EndsWith(AdminProgressFile.Extension, StringComparison.OrdinalIgnoreCase) ||
                                file.EndsWith(".cancel", StringComparison.OrdinalIgnoreCase);
                if (isJobFile && File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // housekeeping must never fail a job
        }
    }
}
