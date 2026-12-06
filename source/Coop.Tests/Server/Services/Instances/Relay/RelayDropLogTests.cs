using Coop.Core.Server.Services.Instances.Relay;
using Coop.Tests.Mocks;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using System.Collections.Concurrent;
using System.Linq;
using Xunit;

namespace Coop.Tests.Server.Services.Instances.Relay;

public class RelayDropLogTests
{
    [Fact]
    public void LogSummary_BurstOfDropsLogsOneCountPerSourceInstanceAndController()
    {
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using var dropLog = new RelayDropLog(logger);
        var peers = new TestNetwork();
        var source = peers.CreatePeer();
        var otherSource = peers.CreatePeer("127.0.0.2");

        for (int i = 0; i < 500; i++)
            dropLog.RecordDrop(source, "battle", "left");
        dropLog.RecordDrop(source, "battle", "other");
        dropLog.RecordDrop(otherSource, "battle", "left");
        dropLog.LogSummary();
        dropLog.LogSummary();

        var counts = sink.Events
            .Select(logEvent => (
                Source: (int)((ScalarValue)logEvent.Properties["PeerId"]).Value,
                Controller: (string)((ScalarValue)logEvent.Properties["ControllerId"]).Value,
                Count: (int)((ScalarValue)logEvent.Properties["Count"]).Value))
            .OrderBy(line => line.Source).ThenBy(line => line.Controller)
            .ToArray();
        Assert.Equal(new[]
        {
            (source.Id, "left", 500),
            (source.Id, "other", 1),
            (otherSource.Id, "left", 1),
        }.OrderBy(line => line.Id).ThenBy(line => line.Item2), counts);
        Assert.All(sink.Events, logEvent => Assert.Equal(LogEventLevel.Warning, logEvent.Level));
    }

    private sealed class CaptureSink : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }
}
