using HezbClean.Core.Models;

namespace HezbClean.Core.Interfaces;

public interface IScanService
{
    Task<ScanResult> ScanAsync(
        string drive,
        bool fullScan,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken);
}

public interface ICleanupExecutor
{
    Task<ExecutionReport> ExecuteAsync(
        CleanupPlan plan,
        IProgress<ExecutionProgress>? progress,
        CancellationToken cancellationToken);
}
