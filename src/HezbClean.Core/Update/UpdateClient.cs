using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HezbClean.Core.Update;

public sealed record UpdateInfo(Version Version, string FileName, Uri DownloadUrl, string Sha256);

/// <summary>
/// Reads the latest GitHub Release and downloads its installer. Release contract:
/// tag "vX.Y.Z" with an asset "HezbClean-Setup-X.Y.Z.exe". Anything else is not an update.
/// </summary>
public static class UpdateClient
{
    private const string LatestUrl = "https://api.github.com/repos/huybq002/Hezb-Clean/releases/latest";
    private const string DownloadPrefix = "https://github.com/huybq002/Hezb-Clean/releases/download/";

    public static UpdateInfo? Parse(string json, Version current)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var release = document.RootElement;
            var tag = release.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!Regex.IsMatch(tag, @"^v\d{1,4}\.\d{1,4}\.\d{1,4}$"))
            {
                return null;
            }

            // Three fields on both sides: assembly "1.2.0.0" is the same release as "v1.2.0".
            var version = Version.Parse(tag[1..]);
            if (version <= new Version(current.Major, current.Minor, Math.Max(0, current.Build)))
            {
                return null;
            }

            var fileName = $"HezbClean-Setup-{tag[1..]}.exe";
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != fileName)
                {
                    continue;
                }

                // Uri resolves "..", so the prefix is checked on the resolved address.
                var url = new Uri(asset.GetProperty("browser_download_url").GetString()!, UriKind.Absolute);
                var digest = asset.GetProperty("digest").GetString();
                return url.AbsoluteUri.StartsWith(DownloadPrefix, StringComparison.Ordinal) &&
                       digest?.StartsWith("sha256:", StringComparison.Ordinal) == true
                    ? new UpdateInfo(version, fileName, url, digest["sha256:".Length..])
                    : null;
            }

            return null;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException
            or InvalidOperationException or UriFormatException or ArgumentNullException)
        {
            return null;
        }
    }

    public static async Task<UpdateInfo?> CheckAsync(HttpClient client, Version current, CancellationToken ct)
    {
        using var response = await client.GetAsync(LatestUrl, ct).ConfigureAwait(false);

        // 404: nothing has been published yet.
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), current);
    }

    /// <summary>Downloads the installer; the final name exists only after the digest matched.</summary>
    public static async Task<string> DownloadAsync(
        HttpClient client, UpdateInfo info, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, info.FileName);
        var partial = target + ".part";

        try
        {
            using var response = await client
                .GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = File.Create(partial))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (total > 0)
                    {
                        progress?.Report(done * 100d / total.Value);
                    }
                }
            }

            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The downloaded file does not match the release checksum.");
            }

            File.Move(partial, target, overwrite: true);
            return target;
        }
        finally
        {
            // Gone already after a successful move.
            File.Delete(partial);
        }
    }
}
