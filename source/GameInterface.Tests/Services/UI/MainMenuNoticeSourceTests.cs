using GameInterface.Services.UI.MainMenuNotices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static GameInterface.Tests.Services.UI.MainMenuNoticeManifestParserTests;

namespace GameInterface.Tests.Services.UI;

public class MainMenuNoticeSourceTests : IDisposable
{
    private static readonly Uri ManifestUrl = new Uri("https://bannerlordcoop.com/notices/notices.json");
    private static readonly Uri VoteImageUrl = new Uri("https://bannerlordcoop.com/notices/vote-moddb.png");
    private static readonly Uri ServerImageUrl = new Uri("https://bannerlordcoop.com/notices/rent-a-server.png");

    private static readonly string TwoNotices = Manifest(
        Notice("vote-moddb", 1, "/notices/vote-moddb.png", "Vote for Co-op", "https://www.moddb.com/mods/bannerlord-coop"),
        Notice("rent-a-server", 2, "/notices/rent-a-server.png", "Rent a server", "https://bannerlordcoop.com/hosting"));

    private readonly string cacheDirectory = Path.Combine(
        Path.GetTempPath(),
        "MainMenuNoticeSourceTests_" + Guid.NewGuid().ToString("N"));
    private readonly FakeWebsite website = new FakeWebsite();

    [Fact]
    public async Task LoadAsync_SiteUp_ReturnsTheNoticesAndCachesThemForWhenItIsDown()
    {
        website.Serve(ManifestUrl, TwoNotices);
        website.Serve(VoteImageUrl, Png(960, 540));
        website.Serve(ServerImageUrl, Png(960, 540));

        var online = await CreateSource().LoadAsync(CancellationToken.None);

        Assert.Equal(new[] { "vote-moddb", "rent-a-server" }, online.Select(notice => notice.Id));
        Assert.Equal(Png(960, 540), File.ReadAllBytes(Path.Combine(cacheDirectory, "vote-moddb.png")));

        website.IsDown = true;
        var offline = await CreateSource().LoadAsync(CancellationToken.None);

        Assert.Equal(new[] { "vote-moddb", "rent-a-server" }, offline.Select(notice => notice.Id));
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("{\"version\":2,\"notices\":[]}")]
    [InlineData("{\"version\":1,\"notices\":[{\"id\":\"a\",\"order\":1,\"imageUrl\":\"https://www.bannerlordcoop.com/notices/a.png\",\"caption\":\"A\",\"linkUrl\":\"https://bannerlordcoop.com/\"}]}")]
    public async Task LoadAsync_BadManifest_ShowsTheCachedNoticesAndKeepsThem(string badManifest)
    {
        await PrimeCacheWithTwoNotices();
        website.Serve(ManifestUrl, badManifest);

        var notices = await CreateSource().LoadAsync(CancellationToken.None);

        Assert.Equal(2, notices.Count);
        website.IsDown = true;
        Assert.Equal(2, (await CreateSource().LoadAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task LoadAsync_SlowSiteAndNoCache_GivesUpAtTheTimeoutWithNoNotices()
    {
        website.Hangs = true;
        var stopwatch = Stopwatch.StartNew();

        var notices = await CreateSource(TimeSpan.FromMilliseconds(200)).LoadAsync(CancellationToken.None);

        Assert.Empty(notices);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task LoadAsync_SlowImageBody_GivesUpAtTheTimeout()
    {
        website.Serve(ManifestUrl, TwoNotices);
        website.Serve(VoteImageUrl, Png(960, 540));
        website.ServeNeverEndingBody(ServerImageUrl);
        var stopwatch = Stopwatch.StartNew();

        var notices = await CreateSource(TimeSpan.FromMilliseconds(200)).LoadAsync(CancellationToken.None);

        Assert.Equal("vote-moddb", Assert.Single(notices).Id);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task LoadAsync_SlowImagesPastTheLoadBudget_GivesUpWithoutWaitingForEveryRequestTimeout()
    {
        website.Serve(ManifestUrl, TwoNotices);
        website.ServeNeverEndingBody(VoteImageUrl);
        website.ServeNeverEndingBody(ServerImageUrl);
        var stopwatch = Stopwatch.StartNew();

        var notices = await CreateSource(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(300)).LoadAsync(CancellationToken.None);

        Assert.Empty(notices);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task LoadAsync_BadImage_DropsThatNoticeUnlessItHasACachedImage()
    {
        website.Serve(ManifestUrl, TwoNotices);
        website.Serve(VoteImageUrl, Encoding.UTF8.GetBytes("<html>not found</html>"));
        website.Serve(ServerImageUrl, Png(4096, 4096));

        Assert.Empty(await CreateSource().LoadAsync(CancellationToken.None));

        await PrimeCacheWithTwoNotices();
        website.Serve(VoteImageUrl, Encoding.UTF8.GetBytes("<html>not found</html>"));

        Assert.Equal(2, (await CreateSource().LoadAsync(CancellationToken.None)).Count);
        Assert.Equal(Png(960, 540), File.ReadAllBytes(Path.Combine(cacheDirectory, "vote-moddb.png")));
    }

    [Fact]
    public async Task LoadAsync_NoticeRemovedFromTheSite_DoesNotComeBackFromTheCache()
    {
        await PrimeCacheWithTwoNotices();
        website.Serve(ManifestUrl, Manifest(
            Notice("rent-a-server", 1, "/notices/rent-a-server.png", "Rent a server", "https://bannerlordcoop.com/hosting")));

        Assert.Equal("rent-a-server", Assert.Single(await CreateSource().LoadAsync(CancellationToken.None)).Id);

        website.IsDown = true;
        Assert.Equal("rent-a-server", Assert.Single(await CreateSource().LoadAsync(CancellationToken.None)).Id);
        Assert.False(File.Exists(Path.Combine(cacheDirectory, "vote-moddb.png")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(cacheDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
        }
    }

    private async Task PrimeCacheWithTwoNotices()
    {
        website.IsDown = false;
        website.Serve(ManifestUrl, TwoNotices);
        website.Serve(VoteImageUrl, Png(960, 540));
        website.Serve(ServerImageUrl, Png(960, 540));
        Assert.Equal(2, (await CreateSource().LoadAsync(CancellationToken.None)).Count);
    }

    private MainMenuNoticeSource CreateSource(TimeSpan? timeout = null, TimeSpan? loadBudget = null)
    {
        return new MainMenuNoticeSource(
            new MainMenuNoticeManifestParser(),
            new MainMenuNoticeCache(MainMenuNoticeCache.DefaultFolderPath, cacheDirectory),
            ManifestUrl,
            new HttpClient(website),
            timeout ?? TimeSpan.FromSeconds(5),
            loadBudget ?? TimeSpan.FromSeconds(30));
    }

    // A PNG header is all the source checks: the signature, then the IHDR chunk with width and height.
    private static byte[] Png(int width, int height)
    {
        var header = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        header.AddRange(Encoding.ASCII.GetBytes("IHDR"));
        header.AddRange(BigEndian(width));
        header.AddRange(BigEndian(height));
        header.AddRange(new byte[] { 8, 6, 0, 0, 0 });
        return header.ToArray();
    }

    private static byte[] BigEndian(int value) =>
        new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };

    private sealed class FakeWebsite : HttpMessageHandler
    {
        private readonly Dictionary<Uri, Func<HttpContent>> files = new Dictionary<Uri, Func<HttpContent>>();

        public bool IsDown { get; set; }
        public bool Hangs { get; set; }

        public void Serve(Uri url, string body) => Serve(url, Encoding.UTF8.GetBytes(body));

        public void Serve(Uri url, byte[] body) => files[url] = () => new ByteArrayContent(body);

        public void ServeNeverEndingBody(Uri url) => files[url] = () => new StreamContent(new NeverEndingStream());

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Hangs) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (IsDown) throw new HttpRequestException("No such host is known.");

            return files.TryGetValue(request.RequestUri!, out var content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = content() }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    // Sends one byte and then stalls like a .NET Framework connection that stops mid-body: the read ignores its
    // cancellation token and only ends when the response is disposed.
    private sealed class NeverEndingStream : Stream
    {
        private readonly TaskCompletionSource<int> disposed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool sentFirstChunk;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (!sentFirstChunk)
            {
                sentFirstChunk = true;
                buffer[offset] = 0x89;
                return 1;
            }

            return await disposed.Task;
        }

        protected override void Dispose(bool disposing)
        {
            disposed.TrySetException(new ObjectDisposedException(nameof(NeverEndingStream)));
            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
