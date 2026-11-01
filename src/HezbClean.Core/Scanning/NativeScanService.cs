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
                if (rule.CategoryId.Equals("windows", StringComparison.OrdinalIgnoreCase) &&
                    root.Equals(SystemPaths.HibernationFile, StringComparison.OrdinalIgnoreCase) &&
                    !SystemPaths.HibernationEnabled)
                {
                    // Hibernation is already off but Windows kept the file
                    // (typically held by a hypervisor): it cannot be reclaimed.
                    continue;
                }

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

            if (categories.All(category => !category.Id.Equals("windows", StringComparison.OrdinalIgnoreCase)))
            {
                // The admin cleanup (DISM, cleanmgr) is offered through this
                // category, so keep it present even when none of its file
                // targets exist (e.g. hiberfil.sys held by a hypervisor).
                categories.Add(new ScanCategory(
                    "windows",
                    "Cat.Windows.Name",
                    "Cat.Windows.Desc",
                    0,
                    0,
                    SafetyLevel.Caution,
                    true,
                    SystemPaths.SystemDrive,
                    Array.Empty<ScanItem>()));
            }

            categories = categories.OrderByDescending(category => category.SizeBytes).ToList();
        }

        var junk = categories.Where(c => c.Safety != SafetyLevel.Keep).ToList();

        return new ScanResult(
            normalizedDrive,
            started,
            DateTimeOffset.Now,
            junk.Sum(c => c.SizeBytes),
            junk.Sum(c => c.ItemCount),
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

        // Each top-level folder of a non-system drive becomes its own category
        // (id "drive:<name>") with Safety=Caution so it can be selected and
        // added to a plan as a MOVE action. Files above the 50 MB threshold are
        // grouped under a read-only "drive" category (Safety=Keep).
        var categories = new List<ScanCategory>();
        foreach (var folder in items.Where(item => Directory.Exists(item.Path)))
        {
            var fileCount = measurements
                .Where(measurement => measurement.Path.Equals(folder.Path, StringComparison.OrdinalIgnoreCase))
                .Sum(measurement => measurement.Measurement.Files);

            categories.Add(new ScanCategory(
                $"drive:{folder.Name}",
                folder.Name,
                "Cat.DriveFolder.Desc",
                folder.SizeBytes,
                fileCount,
                SafetyLevel.Caution,
                false,
                folder.Path,
                new[] { folder }));
        }

        var looseFiles = items
            .Where(item => !Directory.Exists(item.Path))
            .ToList();
        if (looseFiles.Count > 0)
        {
            categories.Add(new ScanCategory(
                "drive",
                $"{drive} · data",
                "Cat.DriveData.Desc",
                looseFiles.Sum(item => item.SizeBytes),
                looseFiles.Count,
                SafetyLevel.Keep,
                false,
                root,
                looseFiles));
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

        var junk = categories.Where(c => c.Safety != SafetyLevel.Keep).ToList();

        return new ScanResult(
            drive,
            started,
            DateTimeOffset.Now,
            junk.Sum(c => c.SizeBytes),
            junk.Sum(c => c.ItemCount),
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
