using GameInterface.Services.Addons.Api;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using System.Collections.Generic;
using Xunit;

namespace GameInterface.Tests.Services.Addons.Api;

public class CoopLoggerTests
{
    // Unescaped, the braces would read as a template property and take the first argument.
    [Fact]
    public void Information_NameHasBraces_StartsTheLineWithTheNameAndKeepsTheArguments()
    {
        var sink = new CollectingSink();
        var logger = new CoopLogger(new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger(), "Ping{Mod}");

        logger.Information("Pinged {Player} {Count} times", "Alice", 3);

        var logEvent = Assert.Single(sink.Events);
        Assert.Equal("[Ping{Mod}] Pinged \"Alice\" 3 times", logEvent.RenderMessage());
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new List<LogEvent>();
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
