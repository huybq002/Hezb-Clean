using System.Net;
using System.Net.Sockets;

namespace HezbClean.Core.LinkGuard;

/// <summary>
/// Offline link risk rules. Every rule targets a trick phishing and malware
/// links rely on; legitimate links rarely trip more than one Suspicious rule.
/// A link is Dangerous when any Dangerous rule fires, or when three or more
/// Suspicious rules fire together.
/// </summary>
public static class UrlRiskAnalyzer
{
    /// <summary>Brand → its official registrable domains. Used for impersonation and typosquat checks.</summary>
    private static readonly (string Brand, string[] Domains)[] Brands =
    {
        ("paypal", new[] { "paypal.com", "paypal.me" }),
        ("apple", new[] { "apple.com", "icloud.com" }),
        ("icloud", new[] { "icloud.com", "apple.com" }),
        ("microsoft", new[] { "microsoft.com", "live.com", "outlook.com", "office.com", "microsoftonline.com", "office365.com", "msn.com", "bing.com", "xbox.com", "skype.com", "sharepoint.com", "windows.com" }),
        ("outlook", new[] { "outlook.com", "live.com", "office.com", "microsoft.com" }),
        ("office365", new[] { "office365.com", "office.com", "microsoft.com" }),
        ("google", new[] { "google.com", "google.com.vn", "gmail.com", "youtube.com", "googleusercontent.com", "gstatic.com", "googleapis.com", "goo.gl", "g.co" }),
        ("gmail", new[] { "gmail.com", "google.com" }),
        ("facebook", new[] { "facebook.com", "fb.com", "fb.me", "facebook.net", "fbcdn.net", "messenger.com", "meta.com" }),
        ("instagram", new[] { "instagram.com" }),
        ("netflix", new[] { "netflix.com" }),
        ("amazon", new[] { "amazon.com", "amazonaws.com" }),
        ("binance", new[] { "binance.com" }),
        ("metamask", new[] { "metamask.io" }),
        ("tiktok", new[] { "tiktok.com" }),
        ("telegram", new[] { "telegram.org", "t.me" }),
        ("zalo", new[] { "zalo.me", "zalo.vn", "zaloapp.com" }),
        ("shopee", new[] { "shopee.vn", "shopee.com" }),
        ("lazada", new[] { "lazada.vn", "lazada.com" }),
        ("tiki", new[] { "tiki.vn" }),
        ("momo", new[] { "momo.vn" }),
        ("vnpay", new[] { "vnpay.vn" }),
        ("vietcombank", new[] { "vietcombank.com.vn" }),
        ("techcombank", new[] { "techcombank.com", "techcombank.com.vn" }),
        ("vietinbank", new[] { "vietinbank.vn" }),
        ("bidv", new[] { "bidv.com.vn" }),
        ("agribank", new[] { "agribank.com.vn" }),
        ("mbbank", new[] { "mbbank.com.vn" }),
        ("tpbank", new[] { "tpbank.vn", "tpb.vn" }),
        ("vpbank", new[] { "vpbank.com.vn" }),
        ("sacombank", new[] { "sacombank.com.vn" }),
        ("acb", new[] { "acb.com.vn" }),
        ("steam", new[] { "steampowered.com", "steamcommunity.com" }),
        ("dichvucong", new[] { "dichvucong.gov.vn" })
    };

    // Official labels that are ordinary words: one edit away hits real sites
    // ("offices", "window"), so they are left out of the typosquat check.
    private static readonly HashSet<string> GenericLabels = new(StringComparer.Ordinal)
    {
        "office", "windows", "outlook", "messenger", "steamcommunity"
    };

    private static readonly HashSet<string> Shorteners = new(StringComparer.OrdinalIgnoreCase)
    {
        "bit.ly", "tinyurl.com", "is.gd", "cutt.ly", "rb.gy", "shorturl.at", "s.id", "t.ly", "tiny.cc",
        "ow.ly", "buff.ly", "rebrand.ly", "bitly.com", "v.gd", "shorte.st", "adf.ly", "tinyurl.is", "u.to"
    };

    private static readonly HashSet<string> RiskyTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "mov", "top", "xyz", "click", "link", "gq", "tk", "ml", "cf", "ga", "work", "rest",
        "cam", "icu", "sbs", "cfd", "lol", "quest", "buzz", "monster", "support", "cyou", "bond"
    };

    private static readonly string[] DownloadExtensions =
    {
        ".exe", ".msi", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse", ".hta", ".jar",
        ".apk", ".lnk", ".iso", ".img", ".pif", ".com", ".reg"
    };

    private static readonly string[] CredentialWords =
    {
        "login", "signin", "sign-in", "logon", "verify", "verification", "account", "password", "passwd",
        "otp", "banking", "wallet", "secure", "update", "confirm", "dangnhap", "xacthuc", "taikhoan", "matkhau"
    };

    public static LinkVerdict Analyze(string rawUrl, Blocklist blocklist)
    {
        var input = (rawUrl ?? string.Empty).Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            return new LinkVerdict(input, string.Empty, string.Empty, LinkRisk.Dangerous,
                new[] { new LinkReason("Link.Reason.Invalid", LinkRisk.Dangerous) });
        }

        var reasons = new List<LinkReason>();

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            reasons.Add(new LinkReason("Link.Reason.Scheme", LinkRisk.Dangerous, uri.Scheme));
            return Verdict(uri, string.Empty, reasons);
        }

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        var displayHost = DomainTools.ToUnicode(host);

        switch (blocklist.Check(uri))
        {
            case LinkRisk.Dangerous:
                reasons.Add(new LinkReason("Link.Reason.Blocklist", LinkRisk.Dangerous));
                break;
            case LinkRisk.Suspicious:
                reasons.Add(new LinkReason("Link.Reason.BlocklistHost", LinkRisk.Suspicious));
                break;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            // http://vietcombank.com.vn@evil.example/ really goes to evil.example.
            reasons.Add(new LinkReason("Link.Reason.UserInfo", LinkRisk.Dangerous, host));
        }

        var isIp = uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ||
                   IPAddress.TryParse(host.Trim('[', ']'), out _);

        if (isIp)
        {
            reasons.Add(new LinkReason("Link.Reason.IpHost", LinkRisk.Suspicious, host));
            if (IsPrivateAddress(host))
            {
                // Local network targets (routers, intranet) are not phishing; keep only the hint.
                reasons.RemoveAll(reason => reason.Key == "Link.Reason.IpHost");
            }
        }
        else
        {
            CheckHost(host, reasons);
        }

        if (!uri.IsDefaultPort)
        {
            reasons.Add(new LinkReason("Link.Reason.UnusualPort", LinkRisk.Suspicious, uri.Port.ToString()));
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath).ToLowerInvariant();
        var download = DownloadExtensions.FirstOrDefault(extension => path.EndsWith(extension, StringComparison.Ordinal));
        if (download is not null)
        {
            // An executable from a bare IP or over plain http is a classic dropper.
            var level = isIp || uri.Scheme == Uri.UriSchemeHttp ? LinkRisk.Dangerous : LinkRisk.Suspicious;
            reasons.Add(new LinkReason("Link.Reason.Download", level, download));
        }

        if (uri.Scheme == Uri.UriSchemeHttp)
        {
            var target = (host + path + uri.Query).ToLowerInvariant();
            if (CredentialWords.Any(word => target.Contains(word, StringComparison.Ordinal)))
            {
                reasons.Add(new LinkReason("Link.Reason.InsecureLogin", LinkRisk.Suspicious));
            }
        }

        if (input.Length > 300)
        {
            reasons.Add(new LinkReason("Link.Reason.VeryLong", LinkRisk.Suspicious));
        }

        return Verdict(uri, displayHost, reasons);
    }

    private static void CheckHost(string host, List<LinkReason> reasons)
    {
        var registrable = DomainTools.RegistrableDomain(host);
        var labels = host.Split('.');
        var officialBrand = Brands.FirstOrDefault(brand =>
            brand.Domains.Any(domain => DomainTools.IsSameOrSubdomain(host, domain)));

        // Punycode: decode and look for Latin/Cyrillic/Greek mixing.
        var unicodeHost = DomainTools.ToUnicode(host);
        var mixedScript = unicodeHost.Split('.')
            .Any(label => DomainTools.ClassifyLabel(label) == DomainTools.ScriptMix.MixedConfusable);
        if (mixedScript)
        {
            reasons.Add(new LinkReason("Link.Reason.Homoglyph", LinkRisk.Dangerous, unicodeHost));
        }
        else if (host.Contains("xn--", StringComparison.Ordinal) &&
                 unicodeHost.Split('.').Any(label => DomainTools.ClassifyLabel(label) == DomainTools.ScriptMix.Other))
        {
            reasons.Add(new LinkReason("Link.Reason.Punycode", LinkRisk.Suspicious, unicodeHost));
        }

        if (officialBrand.Brand is null)
        {
            CheckBrandImpersonation(host, unicodeHost, registrable, reasons);
        }

        if (Shorteners.Contains(registrable) || Shorteners.Contains(host))
        {
            reasons.Add(new LinkReason("Link.Reason.Shortener", LinkRisk.Suspicious, host));
        }

        if (RiskyTlds.Contains(labels[^1]))
        {
            reasons.Add(new LinkReason("Link.Reason.RiskyTld", LinkRisk.Suspicious, "." + labels[^1]));
        }

        if (labels.Length >= 5)
        {
            reasons.Add(new LinkReason("Link.Reason.ManySubdomains", LinkRisk.Suspicious));
        }

        if (DomainTools.ToUnicode(registrable).Count(character => character == '-') >= 3)
        {
            reasons.Add(new LinkReason("Link.Reason.ManyHyphens", LinkRisk.Suspicious));
        }
    }

    private static void CheckBrandImpersonation(string host, string unicodeHost, string registrable, List<LinkReason> reasons)
    {
        // Tokens of the whole host, so "vietcombank.secure-login.top" is caught too.
        var tokens = DomainTools.Skeleton(unicodeHost)
            .Split('.', '-', '_')
            .Where(token => token.Length > 0)
            .ToList();

        foreach (var (brand, _) in Brands)
        {
            // Long brand names may hide inside a token ("paypalsecure");
            // short ones must be a whole token ("acb", "tiki", "momo").
            var brandSkeleton = DomainTools.Skeleton(brand);
            var hit = brand.Length >= 6
                ? tokens.Any(token => token.Contains(brandSkeleton, StringComparison.Ordinal))
                : tokens.Contains(brandSkeleton);
            if (hit)
            {
                reasons.Add(new LinkReason("Link.Reason.BrandImpersonation", LinkRisk.Dangerous, brand));
                return;
            }
        }

        // Typosquat: second-level label one edit away from an official one.
        var label = DomainTools.SecondLevelLabel(host);
        var skeleton = DomainTools.Skeleton(label);
        foreach (var (brand, domains) in Brands)
        {
            foreach (var official in domains)
            {
                var officialLabel = official.Split('.')[0];
                if (officialLabel.Length < 5 || label == officialLabel || GenericLabels.Contains(officialLabel))
                {
                    continue;
                }

                if (skeleton == DomainTools.Skeleton(officialLabel) || DomainTools.EditDistance(label, officialLabel) == 1)
                {
                    reasons.Add(new LinkReason("Link.Reason.Typosquat", LinkRisk.Dangerous, official));
                    return;
                }
            }
        }
    }

    private static bool IsPrivateAddress(string host)
    {
        if (!IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 169 && bytes[1] == 254);
    }

    private static LinkVerdict Verdict(Uri uri, string displayHost, List<LinkReason> reasons)
    {
        var risk = reasons.Any(reason => reason.Level == LinkRisk.Dangerous) ||
                   reasons.Count(reason => reason.Level == LinkRisk.Suspicious) >= 3
            ? LinkRisk.Dangerous
            : reasons.Count > 0 ? LinkRisk.Suspicious : LinkRisk.Safe;

        var host = uri.HostNameType == UriHostNameType.Dns || uri.HostNameType == UriHostNameType.IPv4 ||
                   uri.HostNameType == UriHostNameType.IPv6
            ? uri.IdnHost.TrimEnd('.').ToLowerInvariant()
            : string.Empty;

        return new LinkVerdict(
            uri.AbsoluteUri,
            host,
            string.IsNullOrEmpty(displayHost) ? host : displayHost,
            risk,
            reasons
                .OrderByDescending(reason => reason.Level)
                .ToList());
    }
}
