namespace HezbClean.Core.LinkGuard;

public enum LinkRisk
{
    Safe,
    Suspicious,
    Dangerous
}

/// <summary>One reason a link was flagged.</summary>
/// <param name="Key">Localization key, e.g. "Link.Reason.Blocklist".</param>
/// <param name="Argument">Value substituted into the localized text ({0}), e.g. the impersonated brand.</param>
public sealed record LinkReason(string Key, LinkRisk Level, string? Argument = null);

/// <param name="Url">The analyzed URL, normalized (or the raw input when it could not be parsed).</param>
/// <param name="Host">ASCII host, or empty for an unparsable URL.</param>
/// <param name="DisplayHost">Host as the user would read it (punycode decoded).</param>
public sealed record LinkVerdict(
    string Url,
    string Host,
    string DisplayHost,
    LinkRisk Risk,
    IReadOnlyList<LinkReason> Reasons)
{
    /// <summary>Only http(s) links are ever forwarded to a browser.</summary>
    public bool CanOpen => Uri.TryCreate(Url, UriKind.Absolute, out var uri) &&
                           (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
