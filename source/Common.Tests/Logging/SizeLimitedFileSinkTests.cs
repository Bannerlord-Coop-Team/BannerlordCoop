using Common.Logging;
using Serilog;
using Xunit;

namespace Common.Tests.Logging;

/// <summary>Checks the text visible to live log readers and after the sink closes.</summary>
public class SizeLimitedFileSinkTests : IDisposable
{
    private readonly string path = Path.GetTempFileName();

    [Fact]
    public void ConsecutiveDuplicatesKeepTheFirstEventVisibleAndFlushBeforeTheNextDistinctEvent()
    {
        using var sink = new SizeLimitedFileSink(path, "{Level:u3} {SourceContext} {Message:lj}{NewLine}{Exception}",
            maxFileSizeBytes: 2048, preservedBeginningBytes: 128, compactionTargetBytes: 1536);
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var relay = logger.ForContext("SourceContext", "Relay");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        for (var i = 0; i < 3175; i++)
            relay.Error("missing peer {Peer}", 1);

        Assert.Equal("ERR Relay missing peer 1" + Environment.NewLine, reader.ReadToEnd());

        relay.Error("missing peer {Peer}", 2);
        relay.Error("missing peer {Peer}", 1);
        relay.Warning("missing peer {Peer}", 1);
        logger.ForContext("SourceContext", "Battle").Warning("missing peer {Peer}", 1);

        Assert.Equal("[LOG REPEATED +3174]", reader.ReadLine());
        Assert.Equal("ERR Relay missing peer 2", reader.ReadLine());
        Assert.Equal("ERR Relay missing peer 1", reader.ReadLine());
        Assert.Equal("WRN Relay missing peer 1", reader.ReadLine());
        Assert.Equal("WRN Battle missing peer 1", reader.ReadLine());
        Assert.Null(reader.ReadLine());
    }

    [Fact]
    public void DisposeFlushesTheLastCountThroughTheByteLimit()
    {
        const int limit = 2048;
        var message = new string('é', 37);
        using (var sink = new SizeLimitedFileSink(path, "{Message:lj}{NewLine}", limit, 128, 1536))
        using (var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger())
        {
            logger.Information("startup");
            logger.Information("{Padding}", new string('a', 650));
            logger.Information("{Padding}", new string('b', 650));
            logger.Information("{Padding}", new string('c', 650));
            logger.Information("{Message}", message);
            logger.Information("{Message}", message);
            // Only the pending repeat count takes the file over the cap.
            Assert.InRange(new FileInfo(path).Length, limit - 16L, limit);
        }

        Assert.True(new FileInfo(path).Length <= limit);
        var lines = File.ReadAllLines(path);
        Assert.Equal("startup", lines[0]);
        Assert.StartsWith("[LOG TRUNCATED ", lines[1]);
        Assert.Equal(message, lines[^2]);
        Assert.Equal("[LOG REPEATED +1]", lines[^1]);
    }

    public void Dispose() => File.Delete(path);
}
