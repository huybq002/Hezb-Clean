using HezbClean.Core.Admin;

namespace HezbClean.Core.Security;

/// <summary>
/// Security scan: HezbClean heuristic checks and a Microsoft Defender scan of
/// the requested mode run concurrently, then Defender's detections are read.
/// The heuristic pass is I/O on user folders and Defender scans in its own
/// service, so overlapping them hides the heuristic time almost entirely.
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

    public Task<SecurityScanResult> ScanAsync(
        SecurityScanRequest request,
        IProgress<SecurityProgress>? progress,
        CancellationToken cancellationToken)
        => Task.Run(() => ScanCoreAsync(request, progress, cancellationToken), cancellationToken);

    private async Task<SecurityScanResult> ScanCoreAsync(
        SecurityScanRequest request,
        IProgress<SecurityProgress>? progress,
        CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.Now;
        var phase = new PhaseProgress(progress);

        // Cancels the heuristic pass when the Defender side fails hard (and vice versa).
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var options = HeuristicScanOptions.ForRequest(request, _options());
        var heuristicTask = Task.Run(
            () => HeuristicScanner.Scan(options, phase.ForHeuristic(), linked.Token),
            linked.Token);

        DefenderStatus defender;
        IReadOnlyList<ThreatItem> defenderThreats;
        try
        {
            (defender, defenderThreats) = await RunDefenderAsync(request, phase, linked.Token).ConfigureAwait(false);
        }
        catch
        {
            linked.Cancel();
            await ObserveAsync(heuristicTask).ConfigureAwait(false);
            throw;
        }

        var heuristicThreats = await heuristicTask.ConfigureAwait(false);

        var ordered = heuristicThreats
            .Concat(defenderThreats)
            .OrderByDescending(threat => threat.Severity)
            .ThenBy(threat => threat.Source)
            .ToList();

        return new SecurityScanResult(started, DateTimeOffset.Now, defender, ordered);
    }

    private async Task<(DefenderStatus Status, IReadOnlyList<ThreatItem> Threats)> RunDefenderAsync(
        SecurityScanRequest request,
        PhaseProgress phase,
        CancellationToken cancellationToken)
    {
        phase.Set("Sec.PhaseDefenderCheck");
        var unavailable = await DefenderClient.CheckAvailabilityAsync(cancellationToken).ConfigureAwait(false);
        if (unavailable is { } reason)
        {
            phase.Set(null);
            return (new DefenderStatus(false, false, reason.MessageKey, reason.Detail), Array.Empty<ThreatItem>());
        }

        phase.Set(request.Mode switch
        {
            SecurityScanMode.Quick => "Sec.PhaseDefenderQuick",
            SecurityScanMode.Custom => "Sec.PhaseDefenderCustom",
            _ => "Sec.PhaseDefenderScan"
        });
        var (scanned, scanError) = await DefenderClient.RunScanAsync(request, cancellationToken).ConfigureAwait(false);

        // Read detections even when the scan failed: threats found earlier
        // (real-time protection, previous scans) are still actionable.
        phase.Set("Sec.PhaseDefenderResults");
        var (json, queryError) = await QueryThreatsAsync(cancellationToken).ConfigureAwait(false);
        phase.Set(null);

        IReadOnlyList<ThreatItem> threats = Array.Empty<ThreatItem>();
        if (json is not null)
        {
            try
            {
                threats = DefenderClient.ParseThreats(
                    json,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    System.IO.File.Exists);
            }
            catch (Exception exception)
            {
                queryError = "invalid Defender output: " + exception.Message;
            }
        }

        var messageKey = !scanned
            ? "Sec.Defender.ScanFailed"
            : queryError is not null ? "Sec.Defender.QueryFailed" : null;

        return (new DefenderStatus(true, scanned, messageKey, scanError ?? queryError), threats);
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

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // the primary failure is rethrown by the caller
        }
    }

    /// <summary>
    /// Merges progress from the two concurrent passes: while a Defender phase is
    /// active its label wins, and heuristic reports only update the current path.
    /// </summary>
    private sealed class PhaseProgress
    {
        private readonly IProgress<SecurityProgress>? _inner;
        private volatile string? _defenderPhase;

        public PhaseProgress(IProgress<SecurityProgress>? inner)
        {
            _inner = inner;
        }

        public void Set(string? defenderPhase)
        {
            _defenderPhase = defenderPhase;
            if (defenderPhase is not null)
            {
                _inner?.Report(new SecurityProgress(defenderPhase, string.Empty));
            }
        }

        public IProgress<SecurityProgress>? ForHeuristic()
        {
            if (_inner is null)
            {
                return null;
            }

            return new SyncProgress(report =>
                _inner.Report(report with { PhaseKey = _defenderPhase ?? report.PhaseKey }));
        }
    }

    /// <summary>Forwards reports synchronously (the inner Progress already marshals to the UI).</summary>
    private sealed class SyncProgress : IProgress<SecurityProgress>
    {
        private readonly Action<SecurityProgress> _report;

        public SyncProgress(Action<SecurityProgress> report)
        {
            _report = report;
        }

        public void Report(SecurityProgress value) => _report(value);
    }
}
