using GameInterface.Services.UI.MainMenuNotices;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace GameInterface.Tests.Services.UI;

public class MainMenuNoticeDownloaderTests
{
    private static readonly Uri Url = new Uri("https://bannerlordcoop.com/notices/notice.png");
    private static readonly TimeSpan TestDeadline = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task DownloadAsync_UnresponsiveServer_CancelsWhileWaitingForHeaders()
    {
        using var downloader = new MainMenuNoticeDownloader(new FakeWebsite(), TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            downloader.DownloadAsync(Url, 1024, CancellationToken.None).WaitAsync(TestDeadline));
    }

    [Fact]
    public async Task DownloadAsync_StalledBody_ClosesTheResponseAtTheDeadlineAndDiscardsThePartialBody()
    {
        using var body = new StalledBody();
        using var downloader = new MainMenuNoticeDownloader(new FakeWebsite(body), TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            downloader.DownloadAsync(Url, 1024, CancellationToken.None).WaitAsync(TestDeadline));

        Assert.True(body.ReadStalled);
    }

    private sealed class FakeWebsite : HttpMessageHandler
    {
        private readonly Stream? body;

        public FakeWebsite(Stream? body = null)
        {
            this.body = body;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (body == null) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body!) };
        }
    }

    // A stalled .NET Framework response can ignore the read token and return EOF when closed.
    private sealed class StalledBody : Stream
    {
        private readonly TaskCompletionSource<int> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool sentFirstChunk;

        public bool ReadStalled { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (!sentFirstChunk)
            {
                sentFirstChunk = true;
                buffer[offset] = 0x89;
                return Task.FromResult(1);
            }

            ReadStalled = true;
            return closed.Task;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) closed.TrySetResult(0);
            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
