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
}";

    [Fact]
    public async Task AllowOriginals_OutsideReceivedMessageHandler_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new AllowOriginalsAnalyzer(), Source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(AllowOriginalsAnalyzer.DiagnosticId, diagnostic.Id);
        int localHandlerLine = Source.Split('\n').ToList().FindLastIndex(line => line.Contains("AllowOriginals()"));
        Assert.Equal(localHandlerLine, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }
}
