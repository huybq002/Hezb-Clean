namespace HezbClean.App.Services;

using HezbClean.App.Views;
using HezbClean.Core.LinkGuard;
using HezbClean.Core.Models;

/// <summary>
/// The "--open-url" entry point: Windows starts HezbClean with the clicked link
/// because the user chose HezbClean as their browser. Safe links go straight to
/// the real browser; anything else shows <see cref="LinkWarningWindow"/>.
/// </summary>
public static class LinkGuardRunner
{
    private static readonly TimeSpan BlocklistMaxAge = TimeSpan.FromHours(24);

    public static void Run(string url, AppSettings settings)
    {
        var blocklist = Blocklist.Load();
        var verdict = UrlRiskAnalyzer.Analyze(url, blocklist);

        if (verdict.Risk == LinkRisk.Safe)
        {
            if (TryForward(verdict, settings))
            {
                LinkGuardLog.Write(verdict, "opened");
            }
            else
            {
                LinkGuardLog.Write(verdict, "error");
                Warn(verdict, settings, "Link.NoBrowser");
            }
        }
        else
        {
            Warn(verdict, settings, null);
        }

        // Keep the offline lists fresh even if the main window is never opened.
        // The lists take about a minute to download; a 20 s limit cancelled every attempt and
        // the retry marker then blocked another try for an hour, so they never arrived.
        BlocklistRefresher.RefreshIfDue(blocklist, BlocklistMaxAge, TimeSpan.FromSeconds(90));
    }

    private static void Warn(LinkVerdict verdict, AppSettings settings, string? errorKey)
    {
        var window = new LinkWarningWindow(verdict, errorKey);
        window.ShowDialog();

        if (!window.OpenRequested)
        {
            LinkGuardLog.Write(verdict, "blocked");
            return;
        }

        if (TryForward(verdict, settings))
        {
            LinkGuardLog.Write(verdict, "opened-anyway");
        }
        else
        {
            LinkGuardLog.Write(verdict, "error");
            new LinkWarningWindow(verdict, "Link.NoBrowser").ShowDialog();
        }
    }

    private static bool TryForward(LinkVerdict verdict, AppSettings settings)
    {
        var browser = BrowserIntegration.ResolveForwardBrowser(settings.LinkGuardBrowser);
        return browser is not null && BrowserIntegration.Launch(browser, verdict.Url);
    }

}
