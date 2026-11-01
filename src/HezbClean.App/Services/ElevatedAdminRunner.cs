namespace HezbClean.App.Services;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using HezbClean.Core.Admin;

public sealed class ElevatedAdminRunner : IAdminActionRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<AdminJobResult> RunAsync(AdminJob job, CancellationToken cancellationToken)
    {
        AppPaths.EnsureCreated();
        var jobsDirectory = Path.Combine(AppPaths.Root, "jobs");
        Directory.CreateDirectory(jobsDirectory);

        var jobPath = Path.Combine(jobsDirectory, $"{job.JobId}.job.json");
        var resultPath = Path.Combine(jobsDirectory, $"{job.JobId}.result.json");

        try
        {
            if (File.Exists(resultPath))
            {
                File.Delete(resultPath);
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
            var budgetMinutes = job.Operations.Sum(request => (long)Math.Max(1,
                request.TimeoutMinutes ?? (request.Operation switch
                {
                    AdminOperation.PowerCfgHibernateOff => 2,
                    AdminOperation.DismAnalyze => 15,
                    AdminOperation.DismCleanup => 45,
                    _ => 20
                })));
            var helperDeadline = TimeSpan.FromMinutes(Math.Min(budgetMinutes, 57_000))
                + TimeSpan.FromSeconds(20 * (long)job.Operations.Count + 30);

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(helperDeadline);
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Cancellation and timeout both terminate the elevated helper and
                // descendants. Never wait without a bound if termination fails.
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        using var reapingCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await process.WaitForExitAsync(reapingCts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or OperationCanceledException)
                {
                    // The process may have exited concurrently or resisted termination.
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
}
