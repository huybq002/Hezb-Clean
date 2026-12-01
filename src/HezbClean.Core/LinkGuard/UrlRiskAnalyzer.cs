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
        ("apple", new[] { "apple.com", "icloud.com", "apple-dns.net", "cdn-apple.com", "mzstatic.com", "icloud-content.com" }),
        ("icloud", new[] { "icloud.com", "apple.com", "icloud-content.com" }),
        ("microsoft", new[] { "microsoft.com", "live.com", "outlook.com", "office.com", "microsoftonline.com", "office365.com", "msn.com", "bing.com", "xbox.com", "skype.com", "sharepoint.com", "windows.com" }),
        ("outlook", new[] { "outlook.com", "live.com", "office.com", "microsoft.com" }),
        ("office365", new[] { "office365.com", "office.com", "microsoft.com" }),
        ("google", new[] { "google.com", "google.com.vn", "gmail.com", "youtube.com", "googleusercontent.com", "gstatic.com", "googleapis.com", "goo.gl", "g.co", "googlevideo.com", "googletagmanager.com", "googlesyndication.com", "googleadservices.com", "googletagservices.com", "google-analytics.com", "googleblog.com", "googledomains.com", "withgoogle.com", "googlezip.net", "ggpht.com", "ytimg.com", "youtube-nocookie.com", "doubleclick.net" }),
        ("gmail", new[] { "gmail.com", "google.com" }),
        ("facebook", new[] { "facebook.com", "fb.com", "fb.me", "facebook.net", "fbcdn.net", "messenger.com", "meta.com" }),
        ("instagram", new[] { "instagram.com", "cdninstagram.com", "instagr.am" }),
        ("netflix", new[] { "netflix.com", "netflix.net", "nflxvideo.net", "nflximg.net", "nflxext.com", "nflxso.net" }),
        ("amazon", new[] { "amazon.com", "amazonaws.com", "amazonvideo.com", "amazon-adsystem.com", "media-amazon.com", "ssl-images-amazon.com", "amazontrust.com", "amazonalexa.com", "primevideo.com", "a2z.com", "payments-amazon.com" }),
        ("binance", new[] { "binance.com", "binance.us", "poolbinance.com" }),
        ("metamask", new[] { "metamask.io" }),
        ("tiktok", new[] { "tiktok.com", "tiktokcdn.com", "tiktokv.com", "tiktokcdn-us.com", "tiktokcdn-eu.com", "tiktokv.us", "tiktokv.eu", "tiktokw.us", "tiktokw.eu", "tiktokpangle.us", "byteoversea.com" }),
        ("telegram", new[] { "telegram.org", "t.me", "telegra.ph", "telegram.me" }),
        ("zalo", new[] { "zalo.me", "zalo.vn", "zaloapp.com" }),
        ("shopee", new[] { "shopee.vn", "shopee.com", "shopeemobile.com", "shope.ee" }),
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

    // Words scam hosts put next to a brand name to look official. A brand next to
    // one of these is a strong phishing signal; a brand alone is not.
    private static readonly string[] LureWords = CredentialWords.Concat(new[]
    {
        "support", "helpdesk", "billing", "payment", "recovery", "unlock", "suspend", "alert", "security",
        "auth", "bonus", "gift", "claim", "prize", "refund", "kyc", "khuyenmai", "trungthuong", "nhanqua",
        "hotro", "baomat", "thanhtoan", "xacminh"
    }).ToArray();

    // Top-level domains only the brand itself can register (dns.google, cloud.microsoft).
    private static readonly HashSet<string> BrandOwnedTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "google", "microsoft", "apple", "amazon", "netflix", "youtube", "bing", "office", "azure",
        "windows", "xbox", "skype", "linkedin"
    };

    // Country domains scam sites get for free: a brand on these is not a "country version".
    private static readonly HashSet<string> AbusedCountryTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "tk", "ml", "ga", "cf", "gq", "cc", "ws", "pw", "su", "to"
    };

    private static readonly HashSet<string> CountrySecondLevels = new(StringComparer.Ordinal)
    {
        "com", "co", "net", "org", "gov", "edu", "ac"
    };

    // "hicloud" and "huaweicloud" end in "icloud" by accident: match this brand at the start only.
    private static readonly HashSet<string> PrefixOnlyBrands = new(StringComparer.Ordinal) { "icloud" };

    /// <summary>Contact links open the mail/phone app, not a web page: nothing to block.</summary>
    private static readonly HashSet<string> ContactSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "mailto", "tel", "sms", "callto"
    };

    /// <summary>
    /// What the user typed into "Check a link": adds https:// only when there is no scheme, so
    /// "google.com" and "localhost:8080" become web addresses but "mailto:a@b.com" stays a mail link.
    /// </summary>
    public static string NormalizeTypedUrl(string typed)
    {
        var input = (typed ?? string.Empty).Trim();
        var colon = input.IndexOf(':');
        if (colon > 0)
        {
            var scheme = input[..colon];
            var rest = input[(colon + 1)..];
            var looksLikeScheme = char.IsAsciiLetter(scheme[0]) &&
                                  scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.') &&
                                  !scheme.Contains('.') &&
                                  !(rest.Length > 0 && char.IsAsciiDigit(rest[0])); // host:port
            if (looksLikeScheme)
            {
                return input;
            }
        }

        return "https://" + input;
    }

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
            if (ContactSchemes.Contains(uri.Scheme))
            {
                reasons.Add(new LinkReason("Link.Reason.NotWeb", Weak, uri.Scheme));
            }
            else if (uri.Scheme.Equals("ftp", StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add(new LinkReason("Link.Reason.Ftp", LinkRisk.Suspicious, uri.Scheme));
            }
            else
            {
                reasons.Add(new LinkReason("Link.Reason.Scheme", LinkRisk.Dangerous, uri.Scheme));
            }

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
            reasons.Add(new LinkReason("Link.Reason.UnusualPort", Weak, uri.Port.ToString()));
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
            reasons.Add(new LinkReason("Link.Reason.VeryLong", Weak));
        }

        return Verdict(uri, displayHost, reasons);
    }

    private static void CheckHost(string host, List<LinkReason> reasons)
    {
        var registrable = DomainTools.RegistrableDomain(host);
        var labels = host.Split('.');
        var isOfficial = BrandOwnedTlds.Contains(labels[^1]) ||
                         Brands.Any(brand =>
                             brand.Domains.Any(domain => DomainTools.IsSameOrSubdomain(host, domain)) ||
                             IsBrandCountryVersion(labels, brand.Brand));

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
            // Legitimate non-Latin sites exist; this only counts together with other signals.
            reasons.Add(new LinkReason("Link.Reason.Punycode", Weak, unicodeHost));
        }

        if (!isOfficial)
        {
            CheckBrandImpersonation(host, unicodeHost, labels, reasons);
        }

        if (Shorteners.Contains(registrable) || Shorteners.Contains(host))
        {
            reasons.Add(new LinkReason("Link.Reason.Shortener", Weak, host));
        }

        if (RiskyTlds.Contains(labels[^1]))
        {
            reasons.Add(new LinkReason("Link.Reason.RiskyTld", Weak, "." + labels[^1]));
        }

        if (labels.Length >= 5)
        {
            reasons.Add(new LinkReason("Link.Reason.ManySubdomains", Weak));
        }

        if (DomainTools.ToUnicode(registrable).Count(character => character == '-') >= 3)
        {
            reasons.Add(new LinkReason("Link.Reason.ManyHyphens", Weak));
        }
    }

    /// <summary>
    /// "google.de", "www.amazon.co.uk", "shopee.com.br": the brand's own name on a
    /// country domain. Free scam country domains (tk, ml, ...) do not count.
    /// </summary>
    private static bool IsBrandCountryVersion(string[] labels, string brand)
    {
        static bool CountryCode(string label)
            => label.Length == 2 && label.All(char.IsAsciiLetterLower) && !AbusedCountryTlds.Contains(label);

        var n = labels.Length;
        if (n >= 3 && CountryCode(labels[n - 1]) && CountrySecondLevels.Contains(labels[n - 2]) && labels[n - 3] == brand)
        {
            return true;
        }

        return n >= 2 && CountryCode(labels[n - 1]) && labels[n - 2] == brand;
    }

    // Short brand names collide with real words and other companies (cloud, finance,
    // tdbank), so only these well-known scam targets get typo detection when short.
    private static readonly HashSet<string> ShortTyposquatTargets = new(StringComparer.Ordinal)
    {
        "google", "amazon", "paypal", "netflix", "binance", "shopee", "lazada", "tiktok"
    };

    /// <summary>
    /// One-edit typos. Names of 8+ letters: any single edit. Shorter well-known
    /// targets: only the usual slips: two letters swapped ("googel"), a letter
    /// doubled ("shoppee"), or a letter dropped after the first ("googl").
    /// </summary>
    private static bool IsTypingSlip(string label, string brand)
    {
        if (DomainTools.EditDistance(label, brand) != 1)
        {
            return false;
        }

        if (brand.Length >= 8)
        {
            return true;
        }

        if (!ShortTyposquatTargets.Contains(brand))
        {
            return false;
        }

        if (label.Length == brand.Length)
        {
            var differences = Enumerable.Range(0, label.Length).Where(index => label[index] != brand[index]).ToList();
            return differences.Count == 2 &&
                   differences[1] == differences[0] + 1 &&
                   label[differences[0]] == brand[differences[1]] &&
                   label[differences[1]] == brand[differences[0]];
        }

        if (label.Length == brand.Length + 1)
        {
            for (var index = 1; index < label.Length; index++)
            {
                if (label[index] == label[index - 1] && label.Remove(index, 1) == brand)
                {
                    return true;
                }
            }

            return false;
        }

        return label.Length == brand.Length - 1 &&
               Enumerable.Range(1, brand.Length - 1).Any(index => brand.Remove(index, 1) == label);
    }

    private static List<string> SplitTokens(string host)
        => host.Split('.', '-', '_').Where(token => token.Length > 0).ToList();

    // Long brand names may hide inside a token ("paypalsecure"); short ones must be
    // a whole token ("acb", "tiki", "momo").
    private static bool MatchesBrand(List<string> tokens, string brandText, bool prefixOnly)
    {
        if (brandText.Length < 6)
        {
            return tokens.Contains(brandText);
        }

        return tokens.Any(token =>
            token == brandText ||
            token.StartsWith(brandText, StringComparison.Ordinal) ||
            (!prefixOnly && token.EndsWith(brandText, StringComparison.Ordinal)));
    }

    private static void CheckBrandImpersonation(string host, string unicodeHost, string[] labels, List<LinkReason> reasons)
    {
        var rawTokens = SplitTokens(unicodeHost.ToLowerInvariant());
        var skeletonTokens = SplitTokens(DomainTools.Skeleton(unicodeHost));
        var label = DomainTools.SecondLevelLabel(host);
        var labelSkeleton = DomainTools.Skeleton(label);

        // 1) Typosquat of the brand's own name: look-alike letters ("paypa1"), or a
        //    typing slip away from it. Only brand names are compared, never CDN or
        //    service domains ("mlstatic.com" is not a typo of "mzstatic.com").
        foreach (var (brand, domains) in Brands)
        {
            if (brand.Length < 5 || label.Length < 5 || label == brand || GenericLabels.Contains(brand))
            {
                continue;
            }

            if (labelSkeleton == DomainTools.Skeleton(brand) || IsTypingSlip(label, brand))
            {
                reasons.Add(new LinkReason("Link.Reason.Typosquat", LinkRisk.Dangerous, domains[0]));
                return;
            }
        }

        // 2) Look-alike spelling of a brand inside a longer name ("secure-paypa1.com").
        foreach (var (brand, _) in Brands)
        {
            var prefixOnly = PrefixOnlyBrands.Contains(brand);
            if (MatchesBrand(skeletonTokens, DomainTools.Skeleton(brand), prefixOnly) && !MatchesBrand(rawTokens, brand, prefixOnly))
            {
                reasons.Add(new LinkReason("Link.Reason.BrandImpersonation", LinkRisk.Dangerous, brand));
                return;
            }
        }

        // 3) The real brand name inside someone else's host. Only a scam-style
        //    context (lure word, scam TLD, brand as a sub-domain) makes it strong.
        foreach (var (brand, _) in Brands)
        {
            if (!MatchesBrand(rawTokens, brand, PrefixOnlyBrands.Contains(brand)))
            {
                continue;
            }

            var lure = rawTokens.Any(token => LureWords.Any(word =>
                token == word || (word.Length >= 5 && token.Contains(word, StringComparison.Ordinal))));
            var risky = RiskyTlds.Contains(labels[^1]);
            var asSubdomain = label != brand && labels.Contains(brand);
            // Without a scam-style context the brand name alone is weak evidence:
            // paypalobjects.com, microsoft365.com and google.org are all the brand's own.
            reasons.Add(new LinkReason(
                "Link.Reason.BrandImpersonation",
                lure || risky || asSubdomain ? LinkRisk.Dangerous : Weak,
                brand));
            return;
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

    // Weak signals carry LinkRisk.Safe as their level: they never flag a link alone,
    // only together with other signals.
    private const LinkRisk Weak = LinkRisk.Safe;

    /// <summary>
    /// Any strong (Dangerous) reason is Dangerous. Otherwise reasons are scored:
    /// medium = 2, weak = 1. Score 2+ is Suspicious (one medium, or two weak), 5+ is
    /// Dangerous (e.g. a raw IP over plain http with a login path). Weak reasons are
    /// not shown for links that end up Safe.
    /// </summary>
    private static LinkVerdict Verdict(Uri uri, string displayHost, List<LinkReason> reasons)
    {
        var score = reasons.Sum(reason => reason.Level switch
        {
            LinkRisk.Suspicious => 2,
            LinkRisk.Safe => 1,
            _ => 0
        });

        var risk = reasons.Any(reason => reason.Level == LinkRisk.Dangerous) || score >= 5
            ? LinkRisk.Dangerous
            : score >= 2 ? LinkRisk.Suspicious : LinkRisk.Safe;

        var host = uri.HostNameType == UriHostNameType.Dns || uri.HostNameType == UriHostNameType.IPv4 ||
                   uri.HostNameType == UriHostNameType.IPv6
            ? uri.IdnHost.TrimEnd('.').ToLowerInvariant()
            : string.Empty;

        return new LinkVerdict(
            uri.AbsoluteUri,
            host,
            string.IsNullOrEmpty(displayHost) ? host : displayHost,
            risk,
            // Safe: weak hints stay hidden (noise), except the note that a link is not a web page.
            risk == LinkRisk.Safe
                ? reasons.Where(reason => reason.Key == "Link.Reason.NotWeb").ToList()
                : reasons.OrderByDescending(reason => reason.Level).ToList());
    }
}
