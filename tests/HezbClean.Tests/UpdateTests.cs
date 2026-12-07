using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using HezbClean.Core.Update;
using Xunit;

namespace HezbClean.Tests;

public sealed class UpdateTests : IDisposable
{
    private const string Base = "https://github.com/huybq002/Hezb-Clean/releases/download/";
    private static readonly Version Current = new(1, 2, 0, 0);
    private static readonly byte[] Payload = "installer bytes"u8.ToArray();
    private static readonly string PayloadHash = Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();

    private readonly string _folder = Directory.CreateTempSubdirectory("hezb-update-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static string Json(string tag = "v1.3.0", string name = "HezbClean-Setup-1.3.0.exe",
        string? url = null, string? digest = "sha256:abc")
    {
        url ??= $"{Base}{tag}/{name}";
        var digestJson = digest is null ? "null" : $"\"{digest}\"";
        return $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{name}}","browser_download_url":"{{url}}","digest":{{digestJson}}}]}""";
    }

    [Fact]
    public void Newer_release_is_offered()
    {
        var info = UpdateClient.Parse(Json(), Current);

        Assert.NotNull(info);
        Assert.Equal(new Version(1, 3, 0), info.Version);
        Assert.Equal("HezbClean-Setup-1.3.0.exe", info.FileName);
        Assert.Equal("abc", info.Sha256);
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.1.0")]
    public void Same_or_older_is_ignored(string version)
        => Assert.Null(UpdateClient.Parse(Json($"v{version}", $"HezbClean-Setup-{version}.exe"), Current));

    [Fact]
    public void Broken_contract_is_ignored()
    {
        Assert.Null(UpdateClient.Parse(Json("1.3"), Current));
        Assert.Null(UpdateClient.Parse(Json("v1.3.0-beta"), Current));
        Assert.Null(UpdateClient.Parse(Json(name: "setup.exe"), Current));
        Assert.Null(UpdateClient.Parse(Json(url: "https://example.com/HezbClean-Setup-1.3.0.exe"), Current));
        Assert.Null(UpdateClient.Parse(Json(url: Base + "../../../../evil/x/HezbClean-Setup-1.3.0.exe"), Current));
        Assert.Null(UpdateClient.Parse(Json(digest: null), Current));
        Assert.Null(UpdateClient.Parse("not json", Current));
        Assert.Null(UpdateClient.Parse("[]", Current));
        Assert.Null(UpdateClient.Parse("{}", Current));
    }

    [Fact]
    public async Task No_release_yet_is_not_an_error()
    {
        using var missing = Client(HttpStatusCode.NotFound, new StringContent(""));
        using var limited = Client(HttpStatusCode.Forbidden, new StringContent(""));

        Assert.Null(await UpdateClient.CheckAsync(missing, Current, CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => UpdateClient.CheckAsync(limited, Current, CancellationToken.None));
    }

    [Fact]
    public async Task Download_matching_digest_keeps_file()
    {
        using var client = Client(HttpStatusCode.OK, new ByteArrayContent(Payload));

        var path = await UpdateClient.DownloadAsync(client, Info(PayloadHash), _folder, null, CancellationToken.None);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Download_wrong_digest_deletes_file()
    {
        using var client = Client(HttpStatusCode.OK, new ByteArrayContent(Payload));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => UpdateClient.DownloadAsync(client, Info("00"), _folder, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Broken_download_leaves_nothing()
    {
        using var client = Client(HttpStatusCode.OK, new StreamContent(new BrokenStream()));

        await Assert.ThrowsAnyAsync<Exception>(
            () => UpdateClient.DownloadAsync(client, Info(PayloadHash), _folder, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    private static UpdateInfo Info(string hash) => new(
        new Version(1, 3, 0), "HezbClean-Setup-1.3.0.exe",
        new Uri(Base + "v1.3.0/HezbClean-Setup-1.3.0.exe"), hash);

    private static HttpClient Client(HttpStatusCode status, HttpContent content)
        => new(new FakeHandler(status, content));

    private sealed class FakeHandler(HttpStatusCode status, HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status) { Content = content });
    }

    // Gives a few bytes, then fails like a dropped connection.
    private sealed class BrokenStream : MemoryStream
    {
        private bool _sent;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent) throw new IOException("connection lost");
            _sent = true;
            buffer.Span[0] = 1;
            return ValueTask.FromResult(1);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }
}
