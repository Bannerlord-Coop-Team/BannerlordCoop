using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class GameThreadLookupAnalyzerTests
{
    private const string Source = @"
using Coop.Api.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkThing : ICommand { public readonly string Id; }

// Has no contract, so it never arrives from the network and its handlers run on the publisher's thread.
public readonly struct LocalThing : IEvent { public readonly object Thing; }

public class ThingHandler : IHandler
{
    private readonly ICoopObjects objects;
    private readonly ICoopPlayers players;
    private readonly ICoopGameThread gameThread;

    public ThingHandler(ICoopObjects objects, ICoopPlayers players, ICoopGameThread gameThread)
    {
        this.objects = objects;
        this.players = players;
        this.gameThread = gameThread;
    }

    public void Dispose() { }

    private void Handle_OnNetworkThread(MessagePayload<NetworkThing> obj)
    {
        objects.TryGetObject<object>(obj.What.Id, out var thing);
        players.TryActAsPlayer(obj.What.Id, out var scope);
    }

    private void Handle_OnGameThread(MessagePayload<NetworkThing> obj)
    {
        gameThread.RunSafe(() => objects.TryGetObjectWithLogging<object>(obj.What.Id, out var thing));
        gameThread.RunSafe(() => players.TryActAsPlayer(obj.What.Id, out var scope));
    }

    private void Handle_LocalEvent(MessagePayload<LocalThing> obj)
    {
        objects.TryGetId(obj.What.Thing, out var id);
    }

    // Not a subscription callback, so it runs wherever its caller does.
    private void Apply(string id)
    {
        objects.TryGetObject<object>(id, out var thing);
    }
}";

    [Fact]
    public async Task LookupOutsideRunSafe_InPayloadHandler_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new GameThreadLookupAnalyzer(), Source);

        Assert.All(diagnostics, diagnostic => Assert.Equal(GameThreadLookupAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(
            new[] { "objects.TryGetObject<object>(obj.What.Id, out var thing)", "players.TryActAsPlayer(obj.What.Id, out var scope)" },
            diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }

    // Mid-edit, an unrelated error in the RunSafe lambda must not make its lookups read as outside it.
    [Fact]
    public async Task LookupInsideRunSafe_LambdaHasError_IsNotReported()
    {
        const string source = @"
using Common.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkThing : ICommand { public readonly string Id; }

public class ThingHandler
{
    private readonly ICoopObjects objects;
    private readonly ICoopGameThread gameThread;

    public ThingHandler(ICoopObjects objects, ICoopGameThread gameThread)
    {
        this.objects = objects;
        this.gameThread = gameThread;
    }

    private void Handle(MessagePayload<NetworkThing> obj)
    {
        gameThread.RunSafe(() =>
        {
            if (!objects.TryGetObjectWithLogging<object>(obj.What.Id, out var thing)) return;
            System.Console.WriteLine(misspelled);
        });
    }
}";

        Assert.Empty(await AnalyzerRunner.RunAsync(new GameThreadLookupAnalyzer(), source, allowErrors: true));
    }
}
