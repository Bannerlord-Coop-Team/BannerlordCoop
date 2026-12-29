using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>Gets the main menu notices from bannerlordcoop.com, or the last good copy when the site can't be used.</summary>
public interface IMainMenuNoticeSource
{
    /// <summary>
    /// Refreshes the manifest and images within one download budget. If the manifest is unavailable or invalid,
    /// uses the last good manifest. If an image is unavailable, uses the cached image for that notice, if present.
    /// </summary>
    Task<IReadOnlyList<MainMenuNotice>> LoadAsync(CancellationToken cancellationToken);
}

/// <inheritdoc />
public class MainMenuNoticeSource : IMainMenuNoticeSource
{
    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxImageBytes = 2 * 1024 * 1024;
    private const int MaxImageDimension = 2048;

    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticeSource>();
    // The card stays hidden until the load ends, so a site that is up but slow can't keep it hidden for long.
    private static readonly TimeSpan DefaultLoadBudget = TimeSpan.FromSeconds(15);
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private readonly IMainMenuNoticeManifestParser parser;
    private readonly IMainMenuNoticeCache cache;
    private readonly IMainMenuNoticeDownloader downloader;
    private readonly Uri manifestUrl;
    private readonly TimeSpan loadBudget;

    public MainMenuNoticeSource(
        IMainMenuNoticeManifestParser parser,
        IMainMenuNoticeCache cache,
        IMainMenuNoticeDownloader downloader,
        Uri manifestUrl)
        : this(parser, cache, downloader, manifestUrl, DefaultLoadBudget)
    {
    }

    internal MainMenuNoticeSource(
        IMainMenuNoticeManifestParser parser,
        IMainMenuNoticeCache cache,
        IMainMenuNoticeDownloader downloader,
        Uri manifestUrl,
        TimeSpan loadBudget)
    {
        this.parser = parser;
        this.cache = cache;
        this.downloader = downloader;
        this.manifestUrl = manifestUrl;
        this.loadBudget = loadBudget;
    }

    public async Task<IReadOnlyList<MainMenuNotice>> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The budget stops requests so cached notices can still be shown. Only caller cancellation ends the load.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(loadBudget);

        var notices = await TryRefreshCacheAsync(budget.Token, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return (notices ?? LoadCached()).Where(cache.HasImage).ToList();
    }

    private async Task<IReadOnlyList<MainMenuNotice>> TryRefreshCacheAsync(
        CancellationToken budgetToken,
        CancellationToken cancellationToken)
    {
        var manifest = await TryDownloadAsync(manifestUrl, MaxManifestBytes, budgetToken, cancellationToken)
            .ConfigureAwait(false);
        if (manifest == null) return null;

        var json = Encoding.UTF8.GetString(manifest);
        if (!parser.TryParse(json, manifestUrl, out var notices))
        {
            Logger.Warning("Main menu notices manifest from {Url} was invalid, using the cached notices", manifestUrl);
            return null;
        }

        foreach (var notice in notices)
        {
            if (budgetToken.IsCancellationRequested) break;
            await TryCacheImageAsync(notice, budgetToken, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        TrySaveManifestAndPrune(json, notices);
        return notices;
    }

    private async Task TryCacheImageAsync(
        MainMenuNotice notice,
        CancellationToken budgetToken,
        CancellationToken cancellationToken)
    {
        // A failed download or write keeps the cached image for that notice, if there is one.
        var image = await TryDownloadAsync(notice.ImageUrl, MaxImageBytes, budgetToken, cancellationToken)
            .ConfigureAwait(false);
        if (image == null) return;
        if (!IsUsablePng(image))
        {
            Logger.Warning("Main menu notice image {Url} is not a png up to {Size}px", notice.ImageUrl, MaxImageDimension);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            cache.SaveImage(notice, image);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Logger.Warning(exception, "Could not cache main menu notice image {NoticeId}", notice.Id);
        }
    }

    private void TrySaveManifestAndPrune(string json, IReadOnlyList<MainMenuNotice> notices)
    {
        try
        {
            cache.SaveManifest(json);
            // The previous manifest still needs its images if the replacement fails.
            cache.DeleteImagesExcept(notices);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Logger.Warning(exception, "Could not refresh the cached main menu notices");
        }
    }

    private async Task<byte[]> TryDownloadAsync(
        Uri url,
        int maxBytes,
        CancellationToken budgetToken,
        CancellationToken cancellationToken)
    {
        try
        {
            return await downloader.DownloadAsync(url, maxBytes, budgetToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
                                          or InvalidDataException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Logger.Information("Could not download main menu notice file {Url}: {Reason}",
                url, exception.GetBaseException().Message);
            return null;
        }
    }

    private IReadOnlyList<MainMenuNotice> LoadCached()
    {
        string json;
        try
        {
            if (!cache.TryLoadManifest(out json)) return Array.Empty<MainMenuNotice>();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Logger.Warning(exception, "Could not read the cached main menu notices");
            return Array.Empty<MainMenuNotice>();
        }

        return parser.TryParse(json, manifestUrl, out var notices) ? notices : Array.Empty<MainMenuNotice>();
    }

    // IHDR is always the first chunk: a 4 byte length, "IHDR", then the big-endian width and height.
    private static bool IsUsablePng(byte[] data)
    {
        if (data.Length < 24 || !data.Take(PngSignature.Length).SequenceEqual(PngSignature)) return false;
        if (Encoding.ASCII.GetString(data, 12, 4) != "IHDR") return false;

        var width = ReadBigEndian(data, 16);
        var height = ReadBigEndian(data, 20);
        return width > 0 && height > 0 && width <= MaxImageDimension && height <= MaxImageDimension;
    }

    private static long ReadBigEndian(byte[] data, int offset)
    {
        return ((long)data[offset] << 24) | ((long)data[offset + 1] << 16) | ((long)data[offset + 2] << 8) | data[offset + 3];
    }
}
