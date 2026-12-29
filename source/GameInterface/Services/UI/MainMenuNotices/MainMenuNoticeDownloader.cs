using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>Downloads bounded responses for the notices manifest and images.</summary>
public interface IMainMenuNoticeDownloader
{
    /// <summary>Reads the complete response body up to <paramref name="maxBytes"/> within one request deadline.</summary>
    /// <exception cref="InvalidDataException">The response exceeds <paramref name="maxBytes"/>.</exception>
    /// <exception cref="OperationCanceledException">The deadline elapsed or the caller canceled.</exception>
    /// <exception cref="HttpRequestException">The request failed or the server returned an error status.</exception>
    /// <exception cref="IOException">The response body could not be read.</exception>
    Task<byte[]> DownloadAsync(Uri url, int maxBytes, CancellationToken cancellationToken);
}

/// <inheritdoc />
public class MainMenuNoticeDownloader : IMainMenuNoticeDownloader, IDisposable
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient httpClient;
    private readonly TimeSpan requestTimeout;

    public MainMenuNoticeDownloader() : this(new HttpClientHandler(), DefaultRequestTimeout)
    {
    }

    internal MainMenuNoticeDownloader(HttpMessageHandler handler, TimeSpan requestTimeout)
    {
        // With ResponseHeadersRead, HttpClient.Timeout only covers the headers. Use one deadline for the whole request.
        httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("BannerlordCoop");
        this.requestTimeout = requestTimeout;
    }

    public async Task<byte[]> DownloadAsync(Uri url, int maxBytes, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        var requestToken = timeout.Token;

        try
        {
            using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, requestToken)
                .ConfigureAwait(false);

            // Closing the response also unblocks streams that ignore cancellation during a read.
            using var abortOnCancellation = requestToken.Register(response.Dispose);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw new InvalidDataException($"{url} is larger than {maxBytes} bytes");
            }

            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, requestToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes) throw new InvalidDataException($"{url} is larger than {maxBytes} bytes");
                buffer.Write(chunk, 0, read);
            }

            // If closing the response ended the stream, do not return the partial body as a success.
            requestToken.ThrowIfCancellationRequested();
            return buffer.ToArray();
        }
        catch (Exception exception) when (requestToken.IsCancellationRequested &&
                                          exception is IOException or HttpRequestException or ObjectDisposedException)
        {
            throw new OperationCanceledException("The main menu notice request was canceled.", exception, requestToken);
        }
    }

    public void Dispose() => httpClient.Dispose();
}
