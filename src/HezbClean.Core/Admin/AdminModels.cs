namespace HezbClean.Core.Admin;

public enum AdminOperation
{
    PowerCfgHibernateOff,
    DiskCleanup,
    DismAnalyze,
    DismCleanup,
    DeleteWindowsLeftovers
}

public sealed record AdminOperationRequest(AdminOperation Operation, bool ResetBase = false, int? TimeoutMinutes = null);

public sealed record AdminJob(string JobId, IReadOnlyList<AdminOperationRequest> Operations);

public sealed record AdminOperationResult(AdminOperation Operation, bool Success, string Message, string Output);

public sealed record AdminJobResult(
    string JobId,
    bool Success,
    IReadOnlyList<AdminOperationResult> Operations,
    string Log);

public interface IAdminActionRunner
{
    Task<AdminJobResult> RunAsync(AdminJob job, CancellationToken cancellationToken);
}

public static class AdminJobValidator
{
    public static string? Validate(AdminJob? job)
    {
        if (job is null)
        {
            return "job is null";
        }

        if (string.IsNullOrWhiteSpace(job.JobId))
        {
            return "job id is empty";
        }

        if (job.JobId.Any(character => !char.IsLetterOrDigit(character) && character is not ('-' or '_')))
        {
            return "job id contains invalid characters";
        }

        if (job.Operations.Count == 0)
        {
            return "job has no operations";
        }

        if (job.Operations.Any(request => !Enum.IsDefined(typeof(AdminOperation), request.Operation)))
        {
            return "job contains an unsupported operation";
        }

        return null;
    }
}
