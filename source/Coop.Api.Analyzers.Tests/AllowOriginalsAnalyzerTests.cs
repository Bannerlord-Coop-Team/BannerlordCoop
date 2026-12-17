using System.Linq;
using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class AllowOriginalsAnalyzerTests
{
    private const string Source = @"
using Coop.Api.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkThing : ICommand { }

public readonly struct LocalThing : IEvent { }

public class ThingHandler
{
    private readonly ICoopPatchPolicy patchPolicy;
    private readonly ICoopGameThread gameThread;

    public ThingHandler(ICoopPatchPolicy patchPolicy, ICoopGameThread gameThread)
    {
        this.patchPolicy = patchPolicy;
        this.gameThread = gameThread;
    }

    // Applying a received message, the one place AllowOriginals belongs.
    private void Handle_Received(MessagePayload<NetworkThing> obj)
    {
        gameThread.RunSafe(() =>
        {
            using (patchPolicy.AllowOriginals()) { }
        });
    }

    // A local event runs on the publisher's thread, which is often the server's own logic.
    private void Handle_Local(MessagePayload<LocalThing> obj)
    {
        using (patchPolicy.AllowOriginals()) { }
    }

    // The server's own logic, which has to run with patches live.
    private void Tick()
    {
        using (patchPolicy.AllowOriginals()) { }
    }
}";

    [Fact]
    public async Task AllowOriginals_OutsideReceivedMessageHandler_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new AllowOriginalsAnalyzer(), Source);

        // Every use but the first, which is in the received message's handler.
        var expectedLines = Source.Split('\n')
            .Select((line, index) => (line, index))
            .Where(entry => entry.line.Contains("AllowOriginals()"))
            .Select(entry => entry.index)
            .Skip(1);
        var reportedLines = diagnostics.Select(diagnostic => diagnostic.Location.GetLineSpan().StartLinePosition.Line).OrderBy(line => line);
        Assert.All(diagnostics, diagnostic => Assert.Equal(AllowOriginalsAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(expectedLines, reportedLines);
    }

    // The lambda's containing method is the constructor, so only the lambda itself shows which message it handles.
    [Theory]
    [InlineData("NetworkThing", 0)]
    [InlineData("LocalThing", 1)]
    public async Task AllowOriginals_InInlineCoopHandlerLambda_IsReportedOnlyForALocalEvent(string message, int expected)
    {
        string source = $@"
using Coop.Api.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkThing : ICommand {{ }}

public readonly struct LocalThing : IEvent {{ }}

public class ThingHandler : CoopHandler
{{
    public ThingHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread, ICoopPatchPolicy patchPolicy)
        : base(messageBroker, role, gameThread)
    {{
        OnClient<{message}>(payload =>
        {{
            using (patchPolicy.AllowOriginals()) {{ }}
        }});
    }}
}}";

        Assert.Equal(expected, (await AnalyzerRunner.RunAsync(new AllowOriginalsAnalyzer(), source)).Length);
    }
}
