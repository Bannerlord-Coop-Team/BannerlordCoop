using GameInterface.Services.UI.MainMenuNotices;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        Notice("vote-moddb", 1, "/notices/vote-moddb.png", "Vote for Co-op", "https://competition.taleworlds.com/auth/steam?vote=28"),
        Notice("rent-a-server", 2, "/notices/rent-a-server.png", "Rent a server", "https://bannerlordcoop.com/hosting"));

    private readonly string cacheDirectory = Path.Combine(
        Path.GetTempPath(),
        "MainMenuNoticeSourceTests_" + Guid.NewGuid().ToString("N"));
    private readonly FakeWebsite website = new FakeWebsite();
    private readonly MainMenuNoticeCache cache;

    public MainMenuNoticeSourceTests()
    {
        cache = new MainMenuNoticeCache("Configs/BannerlordCoop/Notices", cacheDirectory);
    }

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

    [Fact]
    public async Task LoadAsync_AllNoticesInvalid_KeepsTheLastGoodCache()
    {
        await PrimeCacheWithTwoNotices();
        website.Serve(ManifestUrl, Manifest(
            Notice("a", 1, "https://www.bannerlordcoop.com/notices/a.png", "A", "https://bannerlordcoop.com/")));

        var notices = await CreateSource().LoadAsync(CancellationToken.None);

        Assert.Equal(2, notices.Count);
        website.IsDown = true;
        Assert.Equal(2, (await CreateSource().LoadAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task LoadAsync_ExhaustedLoadBudget_FallsBackToTheCache()
    {
        await PrimeCacheWithTwoNotices();
        website.Stall(ManifestUrl);

        var notices = await CreateSource(TimeSpan.FromSeconds(1)).LoadAsync(CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { "vote-moddb", "rent-a-server" }, notices.Select(notice => notice.Id));
    }

    [Fact]
    public async Task LoadAsync_CallerCancellation_EndsTheLoadEvenWithACache()
    {
        await PrimeCacheWithTwoNotices();
        website.Stall(ManifestUrl);
        using var cancellation = new CancellationTokenSource();
        var load = CreateSource(Timeout.InfiniteTimeSpan).LoadAsync(cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task LoadAsync_ManifestWriteFails_ShowsFreshNoticesAndKeepsThePreviousOfflineCache()
    {
        await PrimeCacheWithTwoNotices();
        var latestImageUrl = new Uri("https://bannerlordcoop.com/notices/latest.png");
        var latestImage = Png(480, 270);
        website.Serve(ManifestUrl, Manifest(
            Notice("latest", 1, "/notices/latest.png", "Latest notice", "https://bannerlordcoop.com/")));
        website.Serve(latestImageUrl, latestImage);

        var failingCache = new Mock<IMainMenuNoticeCache>(MockBehavior.Strict);
        failingCache.Setup(cache => cache.SaveImage(It.IsAny<MainMenuNotice>(), It.IsAny<byte[]>()))
            .Callback<MainMenuNotice, byte[]>(cache.SaveImage);
        failingCache.Setup(cache => cache.SaveManifest(It.IsAny<string>()))
            .Throws(new IOException("Could not replace the manifest"));
        failingCache.Setup(cache => cache.HasImage(It.IsAny<MainMenuNotice>())).Returns<MainMenuNotice>(cache.HasImage);
        var source = new MainMenuNoticeSource(new MainMenuNoticeManifestParser(), failingCache.Object, website, ManifestUrl);

        var fresh = Assert.Single(await source.LoadAsync(CancellationToken.None));

        failingCache.Verify(cache => cache.SaveManifest(It.IsAny<string>()), Times.Once);
        Assert.Equal("latest", fresh.Id);
        Assert.Equal("Latest notice", fresh.Caption);
        Assert.Equal(latestImage, File.ReadAllBytes(Path.Combine(cacheDirectory, "latest.png")));

        website.IsDown = true;
        var offline = await CreateSource().LoadAsync(CancellationToken.None);

        Assert.True(cache.TryLoadManifest(out var savedManifest));
        Assert.Equal(TwoNotices, savedManifest);
        Assert.Equal(new[] { "vote-moddb", "rent-a-server" }, offline.Select(notice => notice.Id));
        Assert.All(offline, notice => Assert.Equal(Png(960, 540),
            File.ReadAllBytes(Path.Combine(cacheDirectory, cache.GetImagePath(notice).FileName))));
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

    private MainMenuNoticeSource CreateSource(TimeSpan? loadBudget = null)
    {
        return new MainMenuNoticeSource(
            new MainMenuNoticeManifestParser(),
            cache,
            website,
            ManifestUrl,
            loadBudget ?? Timeout.InfiniteTimeSpan);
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

    private sealed class FakeWebsite : IMainMenuNoticeDownloader
    {
        private readonly Dictionary<Uri, Func<CancellationToken, Task<byte[]>>> files = new();

        public bool IsDown { get; set; }
        public void Serve(Uri url, string body) => Serve(url, Encoding.UTF8.GetBytes(body));

        public void Serve(Uri url, byte[] body) => files[url] = _ => Task.FromResult(body);

        public void Stall(Uri url) => files[url] = async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("A stalled request can only be canceled.");
        };

        public Task<byte[]> DownloadAsync(Uri url, int maxBytes, CancellationToken cancellationToken)
        {
            if (IsDown) throw new HttpRequestException("No such host is known.");
            return files.TryGetValue(url, out var download)
                ? download(cancellationToken)
                : throw new HttpRequestException("Not found.");
        }
    }
}
