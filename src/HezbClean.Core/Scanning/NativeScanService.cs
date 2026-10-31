using System.IO;
using HezbClean.Core.Apps;
using HezbClean.Core.Interfaces;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

namespace HezbClean.Core.Scanning;

public sealed class NativeScanService : IScanService
{
    private readonly RuleCatalog _rules;
    private readonly int _parallelism;

    public NativeScanService(RuleCatalog rules, int parallelism = 4)
    {
        _rules = rules;
        _parallelism = Math.Clamp(parallelism, 1, 8);
    }

    public async Task<ScanResult> ScanAsync(
        string drive,
        bool fullScan,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.Now;
        var normalizedDrive = NormalizeDrive(drive);
        var systemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');

        if (!normalizedDrive.Equals(systemDrive, StringComparison.OrdinalIgnoreCase))
        {
            return await ScanDriveContentsAsync(normalizedDrive, started, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        var rules = _rules.All.Where(rule => fullScan || rule.SafeInQuickScan).ToList();
        var jobs = new List<(ScanRule Rule, string Root)>();

        foreach (var rule in rules)
        {
            foreach (var root in _rules.ExpandRoots(rule))
            {
                jobs.Add((rule, root));
            }
        }

        if (jobs.Count == 0)
        {
            return new ScanResult(drive, started, DateTimeOffset.Now, 0, 0, Array.Empty<ScanCategory>());
        }

        progress?.Report(new ScanProgress(0, "Scan.PhasePreparing", string.Empty, 0, 0));

        var sync = new object();
        var measurements = new List<(ScanRule Rule, string Root, ScanMeasurement Measurement)>();
        var completed = 0;
        long scannedBytes = 0;
        var scannedFiles = 0;

        using var gate = new SemaphoreSlim(_parallelism);
        var tasks = jobs.Select(async job =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var measurement = await Task.Run(
                    () => FastScanner.Measure(job.Root, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

                int done;
                long bytes;
                int files;
                lock (sync)
                {
                    measurements.Add((job.Rule, job.Root, measurement));
                    completed++;
                    scannedBytes += measurement.Bytes;
                    scannedFiles += measurement.Files;
                    done = completed;
                    bytes = scannedBytes;
                    files = scannedFiles;
                }

                progress?.Report(new ScanProgress(
                    done * 100d / jobs.Count,
                    done < jobs.Count ? "Scan.PhaseEnumerating" : "Scan.PhaseAggregating",
                    job.Root,
                    bytes,
                    files));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var categories = measurements
            .GroupBy(item => item.Rule)
            .Select(group =>
            {
                var items = group
                    .OrderByDescending(item => item.Measurement.Bytes)
                    .Select(item => new ScanItem(DisplayName(item.Root), item.Root, item.Measurement.Bytes))
                    .ToList();

                return new ScanCategory(
                    group.Key.CategoryId,
                    group.Key.NameKey,
                    group.Key.DescriptionKey,
                    items.Sum(item => item.SizeBytes),
                    group.Sum(item => item.Measurement.Files),
                    group.Key.Safety,
                    group.Key.RequiresAdmin,
                    items[0].Path,
                    items);
            })
            .ToList();

        if (fullScan)
        {
            var appsCategory = await AppInventory.DetectAppsCategory(cancellationToken).ConfigureAwait(false);
            if (appsCategory is not null)
            {
                categories.Add(appsCategory);
            }

            categories = categories.OrderByDescending(category => category.SizeBytes).ToList();
        }

        return new ScanResult(
            normalizedDrive,
            started,
            DateTimeOffset.Now,
            categories.Sum(category => category.SizeBytes),
            categories.Sum(category => category.ItemCount),
            categories);
    }

    private async Task<ScanResult> ScanDriveContentsAsync(
        string drive,
        DateTimeOffset started,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var root = drive.EndsWith('\\') ? drive : drive + "\\";
        if (!Directory.Exists(root))
        {
            return new ScanResult(drive, started, DateTimeOffset.Now, 0, 0, Array.Empty<ScanCategory>());
        }

        progress?.Report(new ScanProgress(0, "Scan.PhasePreparing", root, 0, 0));

        var entries = new List<(string Name, string Path, long Size, bool IsDirectory)>();
        foreach (var entry in FastScanner.Enumerate(root, cancellationToken))
        {
            if (entry.IsReparsePoint)
            {
                continue;
            }

            if (entry.Name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                entry.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                entry.Name.Equals("Windows.old", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (entry.IsDirectory)
            {
                entries.Add((entry.Name, entry.FullPath, 0, true));
            }
            else if (entry.Size >= 50L * 1024 * 1024)
            {
                entries.Add((entry.Name, entry.FullPath, entry.Size, false));
            }
        }

        var sync = new object();
        var measurements = new List<(string Name, string Path, ScanMeasurement Measurement)>();
        var completed = 0;
        long scannedBytes = 0;
        var scannedFiles = 0;

        using var gate = new SemaphoreSlim(_parallelism);
        var tasks = entries.Select(async entry =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var measurement = entry.IsDirectory
                    ? await Task.Run(() => FastScanner.Measure(entry.Path, cancellationToken), cancellationToken)
                        .ConfigureAwait(false)
                    : new ScanMeasurement(entry.Size, 1);

                int done;
                long bytes;
                int files;
                lock (sync)
                {
                    measurements.Add((entry.Name, entry.Path, measurement));
                    completed++;
                    scannedBytes += measurement.Bytes;
                    scannedFiles += measurement.Files;
                    done = completed;
                    bytes = scannedBytes;
                    files = scannedFiles;
                }

                progress?.Report(new ScanProgress(
                    entries.Count == 0 ? 100 : done * 100d / entries.Count,
                    done < entries.Count ? "Scan.PhaseEnumerating" : "Scan.PhaseAggregating",
                    entry.Path,
                    bytes,
                    files));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var items = measurements
            .OrderByDescending(item => item.Measurement.Bytes)
            .Select(item => new ScanItem(item.Name, item.Path, item.Measurement.Bytes))
            .ToList();

        var categories = new List<ScanCategory>();
        if (items.Count > 0)
        {
            categories.Add(new ScanCategory(
                "drive",
                $"{drive} · data",
                "Cat.DriveData.Desc",
                items.Sum(item => item.SizeBytes),
                measurements.Sum(item => item.Measurement.Files),
                SafetyLevel.Keep,
                false,
                root,
                items));
        }

        await AddSpecialCategoryAsync(categories, root, "$Recycle.Bin", "recycle", "Recycle Bin",
            "Cat.Recycle.Desc", false, cancellationToken).ConfigureAwait(false);
        await AddSpecialCategoryAsync(categories, root, "Windows.old", "windowsold", "Windows.old",
            "Cat.WindowsOld.Desc", true, cancellationToken).ConfigureAwait(false);

        progress?.Report(new ScanProgress(
            100,
            "Scan.PhaseAggregating",
            root,
            categories.Sum(category => category.SizeBytes),
            categories.Sum(category => category.ItemCount)));

        return new ScanResult(
            drive,
            started,
            DateTimeOffset.Now,
            categories.Sum(category => category.SizeBytes),
            categories.Sum(category => category.ItemCount),
            categories);
    }

    private static async Task AddSpecialCategoryAsync(
        List<ScanCategory> categories,
        string root,
        string folderName,
        string id,
        string name,
        string descriptionKey,
        bool requiresAdmin,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(root, folderName);
        if (!Directory.Exists(path))
        {
            return;
        }

        var measurement = await Task.Run(() => FastScanner.Measure(path, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        categories.Add(new ScanCategory(
            id,
            name,
            descriptionKey,
            measurement.Bytes,
            measurement.Files,
            SafetyLevel.Keep,
            requiresAdmin,
            path,
            new[] { new ScanItem(folderName, path, measurement.Bytes) }));
    }

    private static string NormalizeDrive(string drive)
    {
        var value = string.IsNullOrWhiteSpace(drive)
            ? Environment.GetEnvironmentVariable("SystemDrive") ?? "C:"
            : drive.Trim();

        value = value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (value.Length == 1 && char.IsLetter(value[0]))
        {
            value += ":";
        }

        return value.ToUpperInvariant();
    }

    private static string DisplayName(string root)
    {
        var trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }
}
