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

    // Mid-edit, an unrelated error must not make a lookup inside RunSafe read as outside it, or hide one that is outside.
    [Fact]
    public async Task CodeHasAnError_ReportsOnlyTheLookupOutsideRunSafe()
    {
        const string source = @"
using Coop.Api.Messaging;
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

    private void Handle_OnGameThread(MessagePayload<NetworkThing> obj)
    {
        gameThread.RunSafe(() =>
        {
            if (!objects.TryGetObjectWithLogging<object>(obj.What.Id, out var inside)) return;
            System.Console.WriteLine(misspelled);
        });
    }

    private void Handle_OnNetworkThread(MessagePayload<NetworkThing> obj)
    {
        if (!objects.TryGetObjectWithLogging<object>(obj.What.Id, out var outside)) return;
        gameThread.RunSafe(() => System.Console.WriteLine(misspelled));
    }
}";

        var diagnostic = Assert.Single(await AnalyzerRunner.RunAsync(new GameThreadLookupAnalyzer(), source, allowErrors: true));

        Assert.Equal(
            "objects.TryGetObjectWithLogging<object>(obj.What.Id, out var outside)",
            diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
    }

    // CoopHandler already runs a subscribed method inside RunSafe, unless the subscription opts out.
    [Fact]
    public async Task LookupInCoopHandlerMethod_IsReportedOnlyWhenOptedOutOfTheGameThread()
    {
        const string source = @"
using Coop.Api.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkThing : ICommand { public readonly string Id; }

[ProtoContract]
public readonly struct NetworkOther : ICommand { public readonly string Id; }

public class ThingHandler : CoopHandler
{
    private readonly ICoopObjects objects;

    public ThingHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread, ICoopObjects objects)
        : base(messageBroker, role, gameThread)
    {
        this.objects = objects;
        OnServer<NetworkThing>(Handle_OnGameThread);
        OnClient<NetworkOther>(Handle_OnNetworkThread, runOnGameThread: false);
    }

    private void Handle_OnGameThread(MessagePayload<NetworkThing> obj)
    {
        objects.TryGetObject<object>(obj.What.Id, out var thing);
    }

    private void Handle_OnNetworkThread(MessagePayload<NetworkOther> obj)
    {
        objects.TryGetObject<object>(obj.What.Id, out var other);
    }
}";

        var diagnostics = await AnalyzerRunner.RunAsync(new GameThreadLookupAnalyzer(), source);

        Assert.Equal(
            new[] { "objects.TryGetObject<object>(obj.What.Id, out var other)" },
            diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }

    // An inline handler's containing method is the constructor, so only the lambda or local function shows it's a handler.
    [Fact]
    public async Task LookupInInlineCoopHandler_IsReportedOnlyWhenOptedOutOfTheGameThread()
    {
        const string source = @"
using Coop.Api.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkThing : ICommand { public readonly string Id; }

public class ThingHandler : CoopHandler
{
    public ThingHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread, ICoopObjects objects)
        : base(messageBroker, role, gameThread)
    {
        OnServer<NetworkThing>(obj => objects.TryGetObject<object>(obj.What.Id, out var onGameThread));
        OnServer<NetworkThing>(obj => objects.TryGetObject<object>(obj.What.Id, out var optedOut), runOnGameThread: false);
        OnBoth<NetworkThing>(obj => objects.TryGetObject<object>(obj.What.Id, out var optedOutByPosition), false);
        OnServer<NetworkThing>(
            obj => gameThread.RunSafe(() => objects.TryGetObject<object>(obj.What.Id, out var moved)), runOnGameThread: false);

        OnClient<NetworkThing>(OnGameThread);
        OnClient<NetworkThing>(OnNetworkThread, false);

        void OnGameThread(MessagePayload<NetworkThing> obj) => objects.TryGetObject<object>(obj.What.Id, out var local);
        void OnNetworkThread(MessagePayload<NetworkThing> obj) => objects.TryGetObject<object>(obj.What.Id, out var localOptedOut);
    }
}";

        var diagnostics = await AnalyzerRunner.RunAsync(new GameThreadLookupAnalyzer(), source);

        Assert.Equal(
            new[]
            {
                "objects.TryGetObject<object>(obj.What.Id, out var optedOut)",
                "objects.TryGetObject<object>(obj.What.Id, out var optedOutByPosition)",
                "objects.TryGetObject<object>(obj.What.Id, out var localOptedOut)",
            },
            diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }
}
