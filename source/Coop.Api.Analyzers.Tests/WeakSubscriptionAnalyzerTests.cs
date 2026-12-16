using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class WeakSubscriptionAnalyzerTests
{
    private const string Source = @"
using Coop.Api;
using Coop.Api.Messaging;

public readonly struct Thing : IEvent { }

public class ThingHandler
{
    private readonly IMessageBroker broker;
    private readonly ICoopGameThread gameThread;
    private int count;

    public ThingHandler(IMessageBroker broker, ICoopGameThread gameThread, string tag)
    {
        this.broker = broker;
        this.gameThread = gameThread;
        broker.Subscribe<Thing>(Handle);
        broker.Subscribe<Thing>(obj => count++);
        broker.Subscribe<Thing>(obj => System.Console.WriteLine(obj.Who));
        broker.Subscribe<Thing>(obj => this.gameThread.RunSafe(() => System.Console.WriteLine(obj.Who)));
        broker.Subscribe<Thing>(obj => System.Console.WriteLine(tag));
        broker.Subscribe<Thing>(HandleStatic);
    }

    private void Handle(MessagePayload<Thing> obj) { }

    private static void HandleStatic(MessagePayload<Thing> obj) { }
}";

    // Handle and the lambdas capturing nothing or only this keep a live target, and so does a nested lambda using the outer one's payload.
    [Fact]
    public async Task SubscriptionWithoutALiveTarget_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new WeakSubscriptionAnalyzer(), Source);

        Assert.All(diagnostics, diagnostic => Assert.Equal(WeakSubscriptionAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(
            new[] { "obj => System.Console.WriteLine(tag)", "HandleStatic" },
            diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }
}
