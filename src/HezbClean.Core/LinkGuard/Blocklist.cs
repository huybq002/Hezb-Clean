using System.IO;
using System.Net.Http;

namespace HezbClean.Core.LinkGuard;

/// <summary>
/// Offline lists of known malicious links: URLhaus malware hosts and phishing
/// hosts (OpenPhish, PhishTank, PhishStats) via the malware-filter project,
/// plus OpenPhish's URL feed. The lists are downloaded to the data folder;
/// looking a link up never sends it anywhere.
/// </summary>
public sealed class Blocklist
{
    // One entry per line: full URLs or bare host names / IPs; '#' and '!' start comments.
    public static readonly IReadOnlyList<(string Name, string Url)> Sources = new[]
    {
        ("urlhaus", "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-domains-online.txt"),
        ("phishing", "https://malware-filter.gitlab.io/malware-filter/phishing-filter-domains.txt"),
        ("openphish", "https://openphish.com/feed.txt")
    };

    /// <summary>
    /// Hosts where unrelated people publish content: a listed URL on one of
    /// these must not condemn the whole host, only that URL.
    /// </summary>
    private static readonly string[] SharedHosts =
    {
        "github.com", "github.io", "githubusercontent.com", "gitlab.io", "bitbucket.io",
        "google.com", "googleusercontent.com", "googleapis.com", "firebaseapp.com", "web.app", "appspot.com",
        "blogspot.com", "weebly.com", "wixsite.com", "wix.com", "square.site", "webflow.io",
        "pages.dev", "workers.dev", "netlify.app", "vercel.app", "herokuapp.com", "glitch.me",
        "onrender.com", "azurewebsites.net", "windows.net", "cloudfront.net", "amazonaws.com",
        "dropbox.com", "dropboxusercontent.com", "onedrive.live.com", "1drv.ms", "sharepoint.com",
        "000webhostapp.com", "replit.dev", "repl.co", "ipfs.io", "discord.com", "discordapp.com",
        "telegra.ph", "notion.site", "canva.site", "forms.gle", "linktr.ee", "sites.google.com"
    };

    private readonly HashSet<string> _urls;
    // Hosts listed on their own (domain lists): the whole host belongs to the attacker.
    private readonly HashSet<string> _hosts;
    // Hosts of listed URLs: the URL is bad, but the host may be shared with others.
    private readonly HashSet<string> _urlHosts;

    private Blocklist(HashSet<string> urls, HashSet<string> urlHosts, HashSet<string> hosts, DateTime? updatedUtc)
    {
        _urls = urls;
        _urlHosts = urlHosts;
        _hosts = hosts;
        HostCount = hosts.Count + urlHosts.Count(host => !hosts.Contains(host));
        UpdatedUtc = updatedUtc;
    }

    public static Blocklist Empty { get; } = new(new(), new(), new(), null);

    public int UrlCount => _urls.Count;

    /// <summary>Distinct listed hosts: bare host entries plus the hosts of listed URLs.</summary>
    public int HostCount { get; }

    /// <summary>Time of the oldest list file, or null when nothing was downloaded yet.</summary>
    public DateTime? UpdatedUtc { get; }

    public static string Folder => Path.Combine(AppRoot.Data, "blocklists");

    public static Blocklist Load() => Load(Folder);

    public static Blocklist Load(string folder)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var urlHosts = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        DateTime? oldest = null;

        foreach (var (name, _) in Sources)
        {
            var path = Path.Combine(folder, name + ".txt");
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    AddEntry(line, urls, urlHosts, hosts);
                }

                var written = File.GetLastWriteTimeUtc(path);
                oldest = oldest is null || written < oldest ? written : oldest;
            }
            catch (IOException)
            {
                // a list being rewritten right now is skipped this time
            }
        }

        return new Blocklist(urls, urlHosts, hosts, oldest);
    }

    /// <summary>Builds a list from raw feed text (URLs or hosts, one per line; '#'/'!' comments).</summary>
    public static Blocklist FromLines(IEnumerable<string> lines)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var urlHosts = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            AddEntry(line, urls, urlHosts, hosts);
        }

        return new Blocklist(urls, urlHosts, hosts, DateTime.UtcNow);
    }

    public bool IsStale(TimeSpan maxAge) => UpdatedUtc is null || DateTime.UtcNow - UpdatedUtc > maxAge;

    /// <summary>
    /// Dangerous: exact URL match, or the host (or a parent) is listed on its
    /// own, e.g. "9email.weebly.com" is the attacker's whole site.
    /// Suspicious: the listed entry is a shared-hosting root itself, or only
    /// another URL on this host is listed and the host is shared hosting.
    /// </summary>
    public LinkRisk Check(Uri uri)
    {
        if (Normalize(uri) is { } key && _urls.Contains(key))
        {
            return LinkRisk.Dangerous;
        }

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (FindListed(_hosts, host) is { } listed)
        {
            return IsSharedRoot(listed) ? LinkRisk.Suspicious : LinkRisk.Dangerous;
        }

        if (!_urlHosts.Contains(host))
        {
            return LinkRisk.Safe;
        }

        return SharedHosts.Any(shared => DomainTools.IsSameOrSubdomain(host, shared))
            ? LinkRisk.Suspicious
            : LinkRisk.Dangerous;
    }

    private static bool IsSharedRoot(string entry)
        => SharedHosts.Any(shared => entry.Equals(shared, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Downloads every source into <see cref="Folder"/>. Each file is replaced
    /// atomically and only when the download succeeded and looks like a list.
    /// </summary>
    public static async Task<(int Updated, string? Error)> UpdateAsync(HttpClient client, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Folder);
        var updated = 0;
        string? error = null;

        foreach (var (name, url) in Sources)
        {
            try
            {
                var text = await client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (FromLines(lines).HostCount == 0)
                {
                    error ??= $"{name}: unexpected content";
                    continue;
                }

                var target = Path.Combine(Folder, name + ".txt");
                // Per-process temp name: two processes refreshing at once must not share a file.
                var temp = $"{target}.{Environment.ProcessId}.tmp";
                try
                {
                    await File.WriteAllLinesAsync(temp, lines, cancellationToken).ConfigureAwait(false);
                    File.Move(temp, target, overwrite: true);
                }
                catch
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch
                    {
                        // leftover temp file is harmless
                    }

                    throw;
                }

                updated++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                error ??= $"{name}: {exception.Message}";
            }
        }

        return (updated, error);
    }

    /// <summary>
    /// HttpClient for the list downloads. On networks whose IPv6 route is broken (common on
    /// home ISPs) the default connect waits for the IPv6 address until the whole request times
    /// out, so e.g. raw.githubusercontent.com never answers although IPv4 works. Try IPv4
    /// first and give each address only a few seconds.
    /// </summary>
    public static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = (await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken)
                        .ConfigureAwait(false))
                    .OrderBy(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
                    .ToList();

                Exception? last = null;
                foreach (var address in addresses)
                {
                    var socket = new System.Net.Sockets.Socket(
                        address.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };

                    try
                    {
                        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        attempt.CancelAfter(TimeSpan.FromSeconds(5));
                        await socket.ConnectAsync(new System.Net.IPEndPoint(address, context.DnsEndPoint.Port), attempt.Token)
                            .ConfigureAwait(false);
                        return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception exception)
                    {
                        socket.Dispose();
                        cancellationToken.ThrowIfCancellationRequested();
                        last = exception;
                    }
                }

                throw last ?? new IOException("no address for " + context.DnsEndPoint.Host);
            }
        };

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return client;
    }

    /// <summary>Canonical form used for exact URL matching: scheme://host/path?query, no fragment, no trailing '/'.</summary>
    public static string? Normalize(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port;
        return $"{uri.Scheme}://{uri.IdnHost.TrimEnd('.').ToLowerInvariant()}{port}{path}{uri.Query}";
    }

    /// <summary>
    /// The listed entry matching the host or one of its parents up to the
    /// registrable domain ("evil.top" covers "login.evil.top"), or null.
    /// </summary>
    private static string? FindListed(HashSet<string> set, string host)
    {
        if (set.Contains(host))
        {
            return host;
        }

        var registrable = DomainTools.RegistrableDomain(host);
        for (var dot = host.IndexOf('.'); dot >= 0 && host.Length - dot - 1 >= registrable.Length; dot = host.IndexOf('.', dot + 1))
        {
            var parent = host[(dot + 1)..];
            if (set.Contains(parent))
            {
                return parent;
            }
        }

        return null;
    }

    private static void AddEntry(string line, HashSet<string> urls, HashSet<string> urlHosts, HashSet<string> hosts)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed[0] is '#' or '!')
        {
            return;
        }

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && Normalize(uri) is { } key)
            {
                urls.Add(key);
                urlHosts.Add(uri.IdnHost.TrimEnd('.').ToLowerInvariant());
            }

            return;
        }

        // Bare host name or IPv4 address.
        // Host sets are ordinal and lowercase: ToLowerInvariant returns the same
        // string when nothing changes, so lowercase feed lines cost no allocation.
        var host = trimmed.TrimEnd('.').ToLowerInvariant();
        if (LooksLikeHost(host))
        {
            hosts.Add(host);
        }
    }

    /// <summary>
    /// Cheap check for feed lines: letters, digits, '-', '_' and dots, at least
    /// one dot. Much faster than Uri.CheckHostName across ~20,000 entries per start.
    /// </summary>
    private static bool LooksLikeHost(string host)
    {
        if (host.Length is 0 or > 253 || host[0] is '.' or '-')
        {
            return false;
        }

        var hasDot = false;
        foreach (var character in host)
        {
            if (character == '.')
            {
                hasDot = true;
            }
            else if (!(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))
            {
                return false;
            }
        }

        return hasDot;
    }
}
