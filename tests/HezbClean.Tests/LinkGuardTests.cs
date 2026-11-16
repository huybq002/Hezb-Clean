using HezbClean.Core.LinkGuard;
using Xunit;

namespace HezbClean.Tests;

public sealed class LinkGuardTests
{
    private static LinkVerdict Analyze(string url, Blocklist? blocklist = null)
        => UrlRiskAnalyzer.Analyze(url, blocklist ?? Blocklist.Empty);

    [Theory]
    [InlineData("https://www.google.com/search?q=hezb")]
    [InlineData("https://vcbdigibank.vietcombank.com.vn/login")]
    [InlineData("https://shopee.vn/product/123")]
    [InlineData("https://github.com/huybq002/Hezb-Clean")]
    [InlineData("https://vnexpress.net/the-gioi")]
    [InlineData("https://zalo.me/g/abc")]
    [InlineData("https://www.facebook.com/groups/123")]
    [InlineData("https://tiktok.com/@user")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("https://xn--tnmin-hsa0954c.vn/")]
    public void LegitimateLinks_AreSafe(string url)
    {
        var verdict = Analyze(url);
        Assert.True(verdict.Risk == LinkRisk.Safe, $"{url}: {string.Join(", ", verdict.Reasons.Select(r => r.Key))}");
    }

    [Theory]
    [InlineData("https://vietcombank-xacthuc.top/login", "Link.Reason.BrandImpersonation")]
    [InlineData("https://secure-paypal.account-update.xyz/", "Link.Reason.BrandImpersonation")]
    [InlineData("https://vietcornbank.com.vn/", "Link.Reason.Typosquat")]
    [InlineData("https://paypa1.com/signin", "Link.Reason.Typosquat")]
    [InlineData("https://faceb00k.com/", "Link.Reason.Typosquat")]
    [InlineData("https://techcombanks.com/", "Link.Reason.Typosquat")]
    [InlineData("https://shoppee.vn/sale", "Link.Reason.Typosquat")]
    [InlineData("https://vietcombank.com.vn@evil.example/", "Link.Reason.UserInfo")]
    [InlineData("https://xn--pple-43d.com/", "Link.Reason.Homoglyph")]
    [InlineData("http://45.67.89.10/invoice.exe", "Link.Reason.Download")]
    [InlineData("javascript:alert(1)", "Link.Reason.Scheme")]
    [InlineData("not a url", "Link.Reason.Invalid")]
    public void PhishingAndMalwareLinks_AreDangerous(string url, string expectedReason)
    {
        var verdict = Analyze(url);
        Assert.Equal(LinkRisk.Dangerous, verdict.Risk);
        Assert.Contains(verdict.Reasons, reason => reason.Key == expectedReason);
    }

    [Theory]
    [InlineData("https://203.0.113.7/page", "Link.Reason.IpHost")]
    [InlineData("http://example.org/account/verify", "Link.Reason.InsecureLogin")]
    [InlineData("https://downloads.example.org/setup.exe", "Link.Reason.Download")]
    public void TrickyLinks_AreSuspicious(string url, string expectedReason)
    {
        var verdict = Analyze(url);
        Assert.Equal(LinkRisk.Suspicious, verdict.Risk);
        Assert.Contains(verdict.Reasons, reason => reason.Key == expectedReason);
    }

    [Theory]
    [InlineData("https://bit.ly/3abcXYZ")]
    [InlineData("https://free-gift.click/")]
    [InlineData("https://example.org:8443/")]
    [InlineData("https://my-new-cool-shop.com/")]
    [InlineData("https://xn--e1afmkfd.xn--p1ai/")]
    public void WeakSignalsAlone_DoNotFlagALink(string url)
    {
        var verdict = Analyze(url);
        Assert.True(verdict.Risk == LinkRisk.Safe, $"{url}: {string.Join(", ", verdict.Reasons.Select(r => r.Key))}");
        Assert.Empty(verdict.Reasons);
    }

    [Theory]
    [InlineData("https://free-gift-now-win.click/")]
    [InlineData("https://bit.ly:8443/x")]
    public void TwoWeakSignals_FlagALinkAsSuspicious(string url)
    {
        Assert.Equal(LinkRisk.Suspicious, Analyze(url).Risk);
    }

    [Theory]
    [InlineData("https://www.google.de/")]
    [InlineData("https://amazon.co.uk/")]
    [InlineData("https://www.google.com.br/")]
    [InlineData("https://shopee.co.id/")]
    [InlineData("https://dns.google/")]
    [InlineData("https://cloud.microsoft/")]
    [InlineData("https://googlevideo.com/")]
    [InlineData("https://tiktokcdn.com/")]
    [InlineData("https://amazon-adsystem.com/")]
    [InlineData("https://hicloud.com/")]
    public void BrandCountryVersionsAndOwnServices_AreNotImpersonation(string url)
    {
        var verdict = Analyze(url);
        Assert.True(verdict.Risk == LinkRisk.Safe || url.Contains("hicloud"), $"{url}: {string.Join(", ", verdict.Reasons.Select(r => r.Key))}");
        Assert.DoesNotContain(verdict.Reasons, reason => reason.Level == LinkRisk.Dangerous);
    }

    [Theory]
    [InlineData("https://cloud.com/")]
    [InlineData("https://tdbank.com/")]
    [InlineData("https://finance.ua/")]
    [InlineData("https://mbank.pl/")]
    [InlineData("https://mlstatic.com/")]
    [InlineData("https://telegra.ph/")]
    [InlineData("https://shope.ee/")]
    [InlineData("https://payments-amazon.com/")]
    [InlineData("https://tiki.ne.jp/")]
    [InlineData("https://hicloud.com/")]
    public void RealSitesThatLookLikeABrand_AreSafe(string url)
    {
        var verdict = Analyze(url);
        Assert.True(verdict.Risk == LinkRisk.Safe, $"{url}: {string.Join(", ", verdict.Reasons.Select(r => r.Key + "/" + r.Level))}");
    }

    [Theory]
    [InlineData("https://gooogle.com/")]
    [InlineData("https://googel.com/")]
    [InlineData("https://paypall.com/")]
    [InlineData("https://shoppee.vn/")]
    [InlineData("https://instragram.com/")]
    [InlineData("https://faceboook.com/")]
    [InlineData("https://techcombanks.com/")]
    public void CommonTypingSlipsOfABrand_AreDangerous(string url)
    {
        var verdict = Analyze(url);
        Assert.Equal(LinkRisk.Dangerous, verdict.Risk);
        Assert.Contains(verdict.Reasons, reason => reason.Key == "Link.Reason.Typosquat");
    }

    [Theory]
    [InlineData("https://google.xyz/")]
    [InlineData("https://paypal.com.evil-site.top/")]
    [InlineData("https://login-google.com/")]
    [InlineData("https://amazon.tk/")]
    [InlineData("https://paypal.evil.com/")]
    [InlineData("https://secure-paypa1.com/")]
    public void BrandInAScamContext_IsStillDangerous(string url)
    {
        Assert.Equal(LinkRisk.Dangerous, Analyze(url).Risk);
    }

    [Theory]
    [InlineData("https://9to5google.com/")]
    [InlineData("https://googlefans.com/")]
    [InlineData("https://paypalobjects.com/")]
    [InlineData("https://google.org/")]
    [InlineData("https://tiki.ne.jp/")]
    public void BrandNameWithoutAScamContext_IsNotFlaggedOnItsOwn(string url)
    {
        Assert.Equal(LinkRisk.Safe, Analyze(url).Risk);
    }

    [Fact]
    public void BrandNameTogetherWithAnotherWeakSignal_IsSuspicious()
    {
        var verdict = Analyze("https://my-google-fans-club.com/");
        Assert.Equal(LinkRisk.Suspicious, verdict.Risk);
        Assert.Contains(verdict.Reasons, reason => reason.Key == "Link.Reason.BrandImpersonation");
    }

    [Fact]
    public void ThreeSuspiciousSignals_EscalateToDangerous()
    {
        var verdict = Analyze("http://203.0.113.7:8080/login");
        Assert.Equal(LinkRisk.Dangerous, verdict.Risk);
    }

    [Fact]
    public void Blocklist_ExactUrlAndHostMatching()
    {
        var blocklist = Blocklist.FromLines(new[]
        {
            "# comment",
            "http://evil-domain.example/payload.bin",
            "https://someone.github.io/phish/index.html",
            "not-a-url"
        });

        Assert.Equal(2, blocklist.UrlCount);

        // Exact URL (case/trailing slash/fragment insensitive on host and path end).
        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("http://EVIL-DOMAIN.example/payload.bin/#x")));
        // Same dedicated host, other path: whole host is malicious.
        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("https://evil-domain.example/other")));
        // Shared hosting: only the listed URL is dangerous, the host is merely suspicious.
        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("https://someone.github.io/phish/index.html")));
        Assert.Equal(LinkRisk.Suspicious, blocklist.Check(new Uri("https://someone.github.io/blog")));
        Assert.Equal(LinkRisk.Safe, blocklist.Check(new Uri("https://other.example/")));

        var verdict = Analyze("https://evil-domain.example/other", blocklist);
        Assert.Equal(LinkRisk.Dangerous, verdict.Risk);
        Assert.Equal("Link.Reason.Blocklist", verdict.Reasons[0].Key);
    }

    [Fact]
    public void Blocklist_HostEntriesCoverSubdomains()
    {
        var blocklist = Blocklist.FromLines(new[]
        {
            "! malware-filter header",
            "fake-bank.top",
            "203.0.113.9",
            "not a host"
        });

        Assert.Equal(2, blocklist.HostCount);
        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("https://fake-bank.top/")));
        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("https://login.secure.fake-bank.top/x")));
        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("http://203.0.113.9/a.exe")));
        Assert.Equal(LinkRisk.Safe, blocklist.Check(new Uri("https://top/")));
        Assert.Equal(LinkRisk.Safe, blocklist.Check(new Uri("https://notfake-bank.top/")));
    }

    [Fact]
    public void Blocklist_BareHostOnSharedHostingIsDangerous()
    {
        // Domain lists name the attacker's own sub-site: the whole sub-domain is bad.
        var blocklist = Blocklist.FromLines(new[] { "9email.weebly.com", "weebly.com" });

        Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("https://9email.weebly.com/")));
        // A shared-hosting root listed by mistake must not condemn every site on it.
        Assert.Equal(LinkRisk.Suspicious, blocklist.Check(new Uri("https://myshop.weebly.com/")));
    }

    [Fact]
    public void Blocklist_LoadsSavedFiles()
    {
        var folder = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllLines(Path.Combine(folder, "urlhaus.txt"), new[] { "# header", "http://1.2.3.4/x.sh" });
            File.WriteAllLines(Path.Combine(folder, "openphish.txt"), new[] { "https://login-bank.example/" });

            var blocklist = Blocklist.Load(folder);

            Assert.Equal(2, blocklist.UrlCount);
            Assert.NotNull(blocklist.UpdatedUtc);
            Assert.False(blocklist.IsStale(TimeSpan.FromHours(1)));
            Assert.Equal(LinkRisk.Dangerous, blocklist.Check(new Uri("https://login-bank.example")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData("login.secure.vietcombank.com.vn", "vietcombank.com.vn")]
    [InlineData("a.b.example.co.uk", "example.co.uk")]
    [InlineData("www.google.com", "google.com")]
    [InlineData("localhost", "localhost")]
    public void RegistrableDomain_HandlesMultiLabelSuffixes(string host, string expected)
    {
        Assert.Equal(expected, DomainTools.RegistrableDomain(host));
    }

    [Fact]
    public void UrlCommand_UsesLauncherWhenPresentElseAppFallback()
    {
        var folder = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var app = Path.Combine(folder, "HezbClean.App.exe");
            Assert.Null(BrowserIntegration.LauncherPathFor(app));
            Assert.Equal($"\"{app}\" --open-url \"%1\"", BrowserIntegration.UrlCommandFor(app));

            var launcher = Path.Combine(folder, BrowserIntegration.LauncherFileName);
            File.WriteAllText(launcher, "x");
            Assert.Equal(launcher, BrowserIntegration.LauncherPathFor(app));
            Assert.Equal($"\"{launcher}\" \"%1\"", BrowserIntegration.UrlCommandFor(app));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void BlocklistRefresher_DueOnlyWhenStaleAndNotRecentlyAttempted()
    {
        var folder = Path.Combine(@"H:\Projects\HezbClean\.test-temp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var never = Blocklist.Load(folder);
            Assert.True(BlocklistRefresher.IsDue(never, TimeSpan.FromHours(24), folder));

            // A failed download leaves the lists stale, but the marker stops retries on every click.
            var marker = Path.Combine(folder, ".last-attempt");
            File.WriteAllText(marker, "x");
            Assert.False(BlocklistRefresher.IsDue(never, TimeSpan.FromHours(24), folder));

            File.SetLastWriteTimeUtc(marker, DateTime.UtcNow - BlocklistRefresher.RetryAfterAttempt - TimeSpan.FromMinutes(1));
            Assert.True(BlocklistRefresher.IsDue(never, TimeSpan.FromHours(24), folder));

            // Fresh lists are never due, whatever the marker says.
            File.WriteAllLines(Path.Combine(folder, "phishing.txt"), new[] { "bad.example" });
            File.Delete(marker);
            Assert.False(BlocklistRefresher.IsDue(Blocklist.Load(folder), TimeSpan.FromHours(24), folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Verdict_OnlyHttpLinksCanBeOpened()
    {
        Assert.True(Analyze("https://example.org/").CanOpen);
        Assert.False(Analyze("file:///C:/Windows/System32/calc.exe").CanOpen);
    }
}
