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
    /// Downloads the manifest and images and refreshes the cache, within one overall time budget. A network
    /// failure, a slow site or a bad manifest falls back to the cached notices, or none. Only notices whose image
    /// is on disk are returned.
    /// </summary>
    Task<IReadOnlyList<MainMenuNotice>> LoadAsync(CancellationToken cancellationToken);
}

/// <inheritdoc />
public class MainMenuNoticeSource : IMainMenuNoticeSource, IDisposable
{
    public static readonly Uri DefaultManifestUrl = new Uri("https://bannerlordcoop.com/notices/notices.json");

    internal const int MaxManifestBytes = 64 * 1024;
    internal const int MaxImageBytes = 2 * 1024 * 1024;
    internal const int MaxImageDimension = 2048;

    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticeSource>();
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(5);
    // The card stays hidden until the load ends, so a site that is up but slow can't keep it hidden for long.
    private static readonly TimeSpan DefaultLoadBudget = TimeSpan.FromSeconds(15);
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private readonly IMainMenuNoticeManifestParser parser;
    private readonly IMainMenuNoticeCache cache;
    private readonly Uri manifestUrl;
    private readonly HttpClient httpClient;
    private readonly TimeSpan requestTimeout;
    private readonly TimeSpan loadBudget;
    private readonly bool ownsClient;

    public MainMenuNoticeSource(IMainMenuNoticeManifestParser parser, IMainMenuNoticeCache cache, Uri manifestUrl)
        : this(parser, cache, manifestUrl, CreateHttpClient(), DefaultRequestTimeout, DefaultLoadBudget, true)
    {
    }

    internal MainMenuNoticeSource(
        IMainMenuNoticeManifestParser parser,
        IMainMenuNoticeCache cache,
        Uri manifestUrl,
        HttpClient httpClient,
        TimeSpan requestTimeout,
        TimeSpan loadBudget,
        bool ownsClient = false)
    {
        this.parser = parser;
        this.cache = cache;
        this.manifestUrl = manifestUrl;
        this.httpClient = httpClient;
        this.requestTimeout = requestTimeout;
        this.loadBudget = loadBudget;
        this.ownsClient = ownsClient;
    }

    public async Task<IReadOnlyList<MainMenuNotice>> LoadAsync(CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(loadBudget);
        try
        {
            var json = Encoding.UTF8.GetString(
                await DownloadAsync(manifestUrl, MaxManifestBytes, budget.Token).ConfigureAwait(false));
            if (parser.TryParse(json, manifestUrl, out var notices))
            {
                return await RefreshCacheAsync(json, notices, budget.Token, cancellationToken).ConfigureAwait(false);
            }

            Logger.Warning("Main menu notices manifest from {Url} was invalid, using the cached notices", manifestUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Logger.Information("Could not get main menu notices from {Url}, using the cached notices: {Reason}",
                manifestUrl, exception.Message);
        }

        return LoadCached();
    }

    public void Dispose()
    {
        if (ownsClient) httpClient.Dispose();
    }

    private async Task<IReadOnlyList<MainMenuNotice>> RefreshCacheAsync(
        string json,
        IReadOnlyList<MainMenuNotice> notices,
        CancellationToken budgetToken,
        CancellationToken cancellationToken)
    {
        foreach (var notice in notices)
        {
            // A failed download or write keeps the cached image for that notice, if there is one.
            var image = await TryDownloadImageAsync(notice, budgetToken, cancellationToken).ConfigureAwait(false);
            if (image == null) continue;

            try
            {
                cache.SaveImage(notice.ImageFileName, image);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Logger.Warning(exception, "Could not cache main menu notice image {File}", notice.ImageFileName);
            }
        }

        cache.SaveManifest(json);
        cache.DeleteImagesExcept(notices.Select(notice => notice.ImageFileName));
        return notices.Where(notice => cache.HasImage(notice.ImageFileName)).ToList();
    }

    private async Task<byte[]> TryDownloadImageAsync(
        MainMenuNotice notice,
        CancellationToken budgetToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var data = await DownloadAsync(notice.ImageUrl, MaxImageBytes, budgetToken).ConfigureAwait(false);
            if (IsUsablePng(data)) return data;

            Logger.Warning("Main menu notice image {Url} is not a png up to {Size}px", notice.ImageUrl, MaxImageDimension);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Logger.Information("Could not download main menu notice image {Url}: {Reason}",
                notice.ImageUrl, exception.Message);
        }

        return null;
    }

    private IReadOnlyList<MainMenuNotice> LoadCached()
    {
        try
        {
            if (!cache.TryLoadManifest(out var json) || !parser.TryParse(json, manifestUrl, out var notices))
            {
                return Array.Empty<MainMenuNotice>();
            }

            return notices.Where(notice => cache.HasImage(notice.ImageFileName)).ToList();
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            Logger.Warning(exception, "Could not read the cached main menu notices");
            return Array.Empty<MainMenuNotice>();
        }
    }

    // HttpClient.Timeout stops at the response headers, so the body read gets its own deadline too.
    private async Task<byte[]> DownloadAsync(Uri url, int maxBytes, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        using var response = await httpClient
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        using var abortOnTimeout = timeout.Token.Register(response.Dispose);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new InvalidDataException($"{url} is larger than {maxBytes} bytes");
        }

        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new InvalidDataException($"{url} is larger than {maxBytes} bytes");
            buffer.Write(chunk, 0, read);
        }

        timeout.Token.ThrowIfCancellationRequested();
        return buffer.ToArray();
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

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = DefaultRequestTimeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BannerlordCoop");
        return client;
    }
}
