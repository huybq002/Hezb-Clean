namespace HezbClean.App.Services;

using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using HezbClean.Core.Models;

public sealed class ReportExporter
{
    public string ExportCsv(ExecutionReport report)
    {
        var path = NextPath("csv");
        var builder = new StringBuilder();
        builder.AppendLine("Action,SizeBytes,SizeGB,Status");
        foreach (var step in report.Steps)
        {
            builder.AppendLine($"{Escape(step.TitleKey)},{step.Bytes},{step.Bytes / 1024d / 1024d / 1024d:0.00},{step.Status}");
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
        return path;
    }

    public string ExportJson(ExecutionReport report)
    {
        var path = NextPath("json");
        var payload = new
        {
            report.FreedBytes,
            report.ActionsDone,
            report.ActionsSkipped,
            report.ActionsFailed,
            DurationSeconds = Math.Round(report.Duration.TotalSeconds, 1),
            Steps = report.Steps.Select(s => new
            {
                s.ActionId,
                s.TitleKey,
                s.Bytes,
                Status = s.Status.ToString(),
                s.MessageKey
            })
        };

        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(true));
        return path;
    }

    public string ExportHtml(ExecutionReport report)
    {
        var path = NextPath("html");
        var rows = string.Join(Environment.NewLine, report.Steps.Select(s =>
            $"<tr><td>{WebUtility.HtmlEncode(s.TitleKey)}</td><td>{s.Bytes / 1024d / 1024d / 1024d:0.00} GB</td><td>{s.Status}</td></tr>"));

        var html = $@"<!doctype html>
<html><head><meta charset=""utf-8""><title>Hezb Cleaner report</title>
<style>
body{{font-family:Segoe UI,Arial,sans-serif;background:#f4f7fb;color:#0f172a;padding:32px}}
.card{{background:#fff;border:1px solid #e2e8f0;border-radius:16px;padding:24px;max-width:760px;margin:auto}}
h1{{font-size:24px;margin:0 0 8px}}
.big{{font-size:40px;font-weight:700;color:#0f766e;margin:16px 0}}
table{{width:100%;border-collapse:collapse;margin-top:16px}}
th,td{{text-align:left;padding:10px;border-bottom:1px solid #e2e8f0;font-size:14px}}
th{{color:#64748b;font-weight:600}}
</style></head>
<body><div class=""card"">
<h1>Hezb Cleaner</h1>
<div>Thời gian: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}</div>
<div class=""big"">{report.FreedBytes / 1024d / 1024d / 1024d:0.0} GB</div>
<div>Đã hoàn tất {report.ActionsDone} mục, bỏ qua {report.ActionsSkipped}, lỗi {report.ActionsFailed}.</div>
<table><thead><tr><th>Hành động</th><th>Dung lượng</th><th>Trạng thái</th></tr></thead>
<tbody>{rows}</tbody></table>
</div></body></html>";

        File.WriteAllText(path, html, new UTF8Encoding(true));
        return path;
    }

    private static string NextPath(string extension)
    {
        AppPaths.EnsureCreated();
        return Path.Combine(AppPaths.Reports, $"HezbClean-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}");
    }

    private static string Escape(string value) => '"' + value.Replace("\"", "\"\"") + '"';
}
