using HezbClean.Core.LinkGuard;
using Xunit;

namespace HezbClean.Tests;

public sealed class LinkCheckerEdgeTests
{
    private static readonly Blocklist Empty = Blocklist.FromLines(Array.Empty<string>());

    [Theory]
    [InlineData("mailto:a@b.com")]
    [InlineData("tel:+84901234567")]
    public void ContactLinks_AreNotCalledDangerous(string url)
    {
        var verdict = UrlRiskAnalyzer.Analyze(url, Empty);
        Assert.NotEqual(LinkRisk.Dangerous, verdict.Risk);
        Assert.NotEmpty(verdict.Reasons);
        Assert.DoesNotContain(verdict.Reasons, reason => reason.Key == "Link.Reason.UserInfo");
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    public void ScriptAndFileLinks_StayDangerous(string url)
        => Assert.Equal(LinkRisk.Dangerous, UrlRiskAnalyzer.Analyze(url, Empty).Risk);

    [Theory]
    [InlineData("https://exampl e.com")]
    [InlineData("http://")]
    [InlineData("not a url")]
    public void AnyNonSafeVerdict_ExplainsItself(string url)
    {
        var verdict = UrlRiskAnalyzer.Analyze(url, Empty);
        if (verdict.Risk != LinkRisk.Safe)
        {
            Assert.NotEmpty(verdict.Reasons);
        }
    }

    [Theory]
    [InlineData("google.com", "https://google.com")]
    [InlineData("localhost:8080", "https://localhost:8080")]
    [InlineData("192.168.1.1:80/admin", "https://192.168.1.1:80/admin")]
    [InlineData("mailto:a@b.com", "mailto:a@b.com")]
    [InlineData("ftp://example.com/a", "ftp://example.com/a")]
    [InlineData("javascript:alert(1)", "javascript:alert(1)")]
    public void TypedInput_GetsHttpsOnlyWhenItHasNoScheme(string typed, string expected)
        => Assert.Equal(expected, UrlRiskAnalyzer.NormalizeTypedUrl(typed));
}
