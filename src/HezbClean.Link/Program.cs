using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using HezbClean.Core;
using HezbClean.Core.LinkGuard;

// Registered with Windows as a web browser. Windows runs: HezbClean.Link.exe "<url>".
//   safe link                     -> open it in the user's real browser, done
//   suspicious / dangerous link   -> hand it to HezbClean.App (warning window)
//   no browser to open it with    -> hand it to HezbClean.App (explains the problem)
// Nothing here may block on the network or show WPF: the user is waiting for a link to open.

var url = args.LastOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal)) ?? string.Empty;
var settings = ReadSettings();

if (url.Length == 0)
{
    // Started from the Start menu "browser" entry rather than by a link click.
    return HandOffToApp(null, settings.Language) ? 0 : 1;
}

var blocklist = Blocklist.Load();
var verdict = UrlRiskAnalyzer.Analyze(url, blocklist);

if (verdict.Risk == LinkRisk.Safe)
{
    var browser = BrowserIntegration.ResolveForwardBrowser(settings.Browser);
    if (browser is not null && BrowserIntegration.Launch(browser, verdict.Url))
    {
        LinkGuardLog.Write(verdict, "opened");

        // The link is already open; refresh the offline lists afterwards, at most
        // once an hour and by one process at a time.
        BlocklistRefresher.RefreshIfDue(blocklist, TimeSpan.FromHours(24), TimeSpan.FromSeconds(20));
        return 0;
    }
}

return HandOffToApp(url, settings.Language) ? 0 : 1;

static bool HandOffToApp(string? url, string language)
{
    var app = Path.Combine(AppContext.BaseDirectory, "HezbClean.App.exe");
    try
    {
        if (File.Exists(app))
        {
            var start = new ProcessStartInfo(app) { UseShellExecute = false };
            if (url is not null)
            {
                start.ArgumentList.Add(BrowserIntegration.OpenUrlArgument);
                start.ArgumentList.Add(url);
            }

            using var process = Process.Start(start);
            if (process is not null)
            {
                return true;
            }
        }
    }
    catch
    {
        // fall through to the message box
    }

    // Never open a link that was not cleared; tell the user instead of failing silently.
    var vietnamese = !language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    NativeMethods.MessageBoxW(
        IntPtr.Zero,
        vietnamese
            ? "Hezb Cleaner không mở được cửa sổ kiểm tra link, nên link chưa được mở. Hãy cài lại Hezb Cleaner."
            : "Hezb Cleaner could not open its link check window, so the link was not opened. Please reinstall Hezb Cleaner.",
        "Hezb Cleaner · Link Guard",
        0x00000030 | 0x00040000); // MB_ICONWARNING | MB_TOPMOST
    return false;
}

// Only two string values are needed. Loading System.Text.Json just for them costs
// tens of milliseconds on every link click, so a plain string value is read
// directly; anything with escapes or an unexpected shape falls back to the parser.
static (string Browser, string Language) ReadSettings()
{
    try
    {
        if (!File.Exists(AppRoot.SettingsFile))
        {
            return (string.Empty, "vi-VN");
        }

        var text = File.ReadAllText(AppRoot.SettingsFile);
        var browser = QuickStringValue(text, "LinkGuardBrowser");
        var language = QuickStringValue(text, "Language");
        if (browser is not null && language is not null)
        {
            return (browser, language);
        }

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        return (
            root.TryGetProperty("LinkGuardBrowser", out var b) ? b.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("Language", out var l) ? l.GetString() ?? "vi-VN" : "vi-VN");
    }
    catch
    {
        // unreadable settings: defaults
    }

    return (string.Empty, "vi-VN");
}

// Returns the value of a top-level `"name": "value"` pair when the value has no
// escape sequences; null when the key is absent or the value needs a real parser.
static string? QuickStringValue(string json, string name)
{
    var key = "\"" + name + "\"";
    var index = json.IndexOf(key, StringComparison.Ordinal);
    if (index < 0)
    {
        return null;
    }

    var position = index + key.Length;
    while (position < json.Length && json[position] is ' ' or '\t' or '\r' or '\n')
    {
        position++;
    }

    if (position >= json.Length || json[position] != ':')
    {
        return null;
    }

    position++;
    while (position < json.Length && json[position] is ' ' or '\t' or '\r' or '\n')
    {
        position++;
    }

    if (position >= json.Length || json[position] != '"')
    {
        return null;
    }

    var end = json.IndexOf('"', position + 1);
    if (end < 0)
    {
        return null;
    }

    var value = json.Substring(position + 1, end - position - 1);
    return value.Contains('\\') ? null : value;
}

internal static class NativeMethods
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
