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
        catch
        {
            // stale result cleanup is best-effort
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
                    Arguments = $"\"{jobPath}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                }
            };

            process.Start();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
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
                return JsonSerializer.Deserialize<AdminJobResult>(text)
                       ?? new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "empty result");
            }
            catch
            {
                // fall through to failure result
            }
        }

        return new AdminJobResult(job.JobId, false, Array.Empty<AdminOperationResult>(), "helper produced no result");
    }
}
