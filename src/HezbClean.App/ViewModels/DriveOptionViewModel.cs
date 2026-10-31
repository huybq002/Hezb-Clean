namespace HezbClean.App.ViewModels;

using System.IO;
using HezbClean.App.Infrastructure;

public sealed class DriveOptionViewModel
{
    public DriveOptionViewModel(string name, string label, long totalBytes, long freeBytes)
    {
        Name = name;
        Label = label;
        TotalBytes = totalBytes;
        FreeBytes = freeBytes;
    }

    public string Name { get; }
    public string Label { get; }
    public long TotalBytes { get; }
    public long FreeBytes { get; }
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes <= 0 ? 0 : UsedBytes * 100d / TotalBytes;
    public string FreeText => Formatting.Size(FreeBytes);
    public string TotalText => Formatting.Size(TotalBytes);

    public static IReadOnlyList<DriveOptionViewModel> Load()
    {
        var drives = new List<DriveOptionViewModel>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed || drive.TotalSize < 1L * 1024 * 1024 * 1024)
                    {
                        continue;
                    }

                    var label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? drive.Name.TrimEnd('\\')
                        : $"{drive.Name.TrimEnd('\\')} · {drive.VolumeLabel}";

                    drives.Add(new DriveOptionViewModel(drive.Name.TrimEnd('\\'), label, drive.TotalSize, drive.AvailableFreeSpace));
                }
                catch
                {
                    // ignore unavailable drive
                }
            }
        }
        catch
        {
            // ignore drive enumeration errors
        }

        if (drives.Count == 0)
        {
            drives.Add(new DriveOptionViewModel("C:", "C:", 237L * 1024 * 1024 * 1024, 116L * 1024 * 1024 * 1024));
        }

        return drives;
    }
}
