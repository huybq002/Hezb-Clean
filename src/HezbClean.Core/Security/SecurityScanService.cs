using HezbClean.Core.Admin;

namespace HezbClean.Core.Security;

/// <summary>
/// Full security scan: heuristic checks first (seconds), then a Microsoft
/// Defender full scan (can take a long time), then the detections are read.
/// </summary>
public sealed class SecurityScanService
{
    private readonly IAdminActionRunner? _adminRunner;
    private readonly Func<HeuristicScanOptions> _options;

    public SecurityScanService(IAdminActionRunner? adminRunner, Func<HeuristicScanOptions>? options = null)
    {
        _adminRunner = adminRunner;
        _options = options ?? HeuristicScanOptions.Default;
    }

    public Task<SecurityScanResult> ScanAsync(IProgress<SecurityProgress>? progress, CancellationToken cancellationToken)
        => Task.Run(() => ScanCoreAsync(progress, cancellationToken), cancellationToken);

    private async Task<SecurityScanResult> ScanCoreAsync(
        IProgress<SecurityProgress>? progress,
        CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.Now;
        var threats = new List<ThreatItem>(HeuristicScanner.Scan(_options(), progress, cancellationToken));

        progress?.Report(new SecurityProgress(null, "Sec.PhaseDefenderCheck", string.Empty));
        var unavailable = await DefenderClient.CheckAvailabilityAsync(cancellationToken).ConfigureAwait(false);
        if (unavailable is { } reason)
        {
            return new SecurityScanResult(started, DateTimeOffset.Now,
                new DefenderStatus(false, false, reason.MessageKey, reason.Detail), threats);
        }

        progress?.Report(new SecurityProgress(null, "Sec.PhaseDefenderScan", string.Empty));
        var (scanned, scanError) = await DefenderClient.RunFullScanAsync(cancellationToken).ConfigureAwait(false);

        // Read detections even when the scan failed: threats found earlier
        // (real-time protection, previous scans) are still actionable.
        progress?.Report(new SecurityProgress(null, "Sec.PhaseDefenderResults", string.Empty));
        var (json, queryError) = await QueryThreatsAsync(cancellationToken).ConfigureAwait(false);

        if (json is not null)
        {
            try
            {
                threats.AddRange(DefenderClient.ParseThreats(
                    json,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            }
            catch (Exception exception)
            {
                queryError = "invalid Defender output: " + exception.Message;
            }
        }

        var messageKey = !scanned
            ? "Sec.Defender.ScanFailed"
            : queryError is not null ? "Sec.Defender.QueryFailed" : null;

        var ordered = threats
            .OrderByDescending(threat => threat.Severity)
            .ThenBy(threat => threat.Source)
            .ToList();

        return new SecurityScanResult(
            started,
            DateTimeOffset.Now,
            new DefenderStatus(true, scanned, messageKey, scanError ?? queryError),
            ordered);
    }

    private async Task<(string? Json, string? Error)> QueryThreatsAsync(CancellationToken cancellationToken)
    {
        var (json, error) = await DefenderClient.QueryThreatsAsync(cancellationToken).ConfigureAwait(false);
        if (json is not null || _adminRunner is null)
        {
            return (json, error);
        }

        // Standard accounts may be denied Get-MpThreat: retry through the
        // elevated helper (one UAC prompt).
        var result = await _adminRunner.RunAsync(
                new AdminJob(
                    $"defender-{DateTime.Now:yyyyMMdd-HHmmss}",
                    new[] { new AdminOperationRequest(AdminOperation.DefenderListThreats) }),
                cancellationToken)
            .ConfigureAwait(false);

        var operation = result.Operations.FirstOrDefault();
        return operation is { Success: true } && !string.IsNullOrWhiteSpace(operation.Output)
            ? (operation.Output.Trim(), null)
            : (null, operation?.Message ?? result.Log);
    }
}
