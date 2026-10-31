namespace HezbClean.App.Services;

using System.IO;
using System.Text;
using HezbClean.Core.Models;

public static class ScanLog
{
    public static void Write(ScanResult result)
    {
        try
        {
            AppPaths.EnsureCreated();
            var path = Path.Combine(AppPaths.Logs, $"scan-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var builder = new StringBuilder();
            builder.AppendLine($"Drive={result.Drive} Preview={result.IsPreview} TotalBytes={result.TotalBytes} TotalFiles={result.TotalFiles}");
            foreach (var category in result.Categories)
            {
                builder.AppendLine(
                    $"{category.Id}\t{category.SizeBytes}\t{category.ItemCount}\t{category.Safety}\tAdmin={category.RequiresAdmin}\t{category.Path}");
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
        }
        catch
        {
            // logging must never break a scan
        }
    }
}
