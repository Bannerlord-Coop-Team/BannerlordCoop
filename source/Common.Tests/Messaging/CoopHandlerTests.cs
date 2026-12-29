using Common.Messaging;
using Coop.Api.Messaging;
using Coop.Api;
using Moq;
using System.Runtime.CompilerServices;

namespace Common.Tests.Messaging;

/// <summary>Covers which side a <see cref="CoopHandler"/> subscription runs on, which thread, and how long it lives.</summary>
public class CoopHandlerTests
{
    private sealed class ProbeMessage : IMessage
    {
    }

    private sealed class OtherProbeMessage : IMessage
    {
    }

    /// <summary>Queues game-thread work until the test runs it.</summary>
    private sealed class QueuedGameThread : ICoopGameThread
    {
        public List<Action> Queued { get; } = new List<Action>();

        public void RunSafe(Action action) => Queued.Add(action);

        public void RunQueued()
        {
            foreach (var action in Queued) action();
            Queued.Clear();
        }
    }

    /// <summary>Exposes the protected subscribe methods to the tests.</summary>
    private sealed class ProbeHandler : CoopHandler
    {
        public ProbeHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread)
            : base(messageBroker, role, gameThread)
        {
        }

        public int DisposeCount { get; private set; }

        public void SubscribeOnServer<T>(Action<MessagePayload<T>> handler, bool runOnGameThread = true) where T : IMessage =>
            OnServer(handler, runOnGameThread);

        public void SubscribeOnClient<T>(Action<MessagePayload<T>> handler) where T : IMessage => OnClient(handler);

        public void SubscribeOnBoth<T>(Action<MessagePayload<T>> handler) where T : IMessage => OnBoth(handler);

        public void DropSubscription<T>(Action<MessagePayload<T>> handler) where T : IMessage => Unsubscribe(handler);

        protected override void OnDispose() => DisposeCount++;
    }

    private readonly MessageBroker broker = new MessageBroker();
    private readonly QueuedGameThread gameThread = new QueuedGameThread();
    private readonly List<string> received = new List<string>();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Publish_CallsOnlyTheSubscriptionsForThisSide(bool isServer)
    {
        // Subscribes as the other side, because an E2E instance's role is only set while it runs
        var role = new Mock<ICoopRole>();
        SetSide(role, !isServer);
        var handler = new ProbeHandler(broker, role.Object, gameThread);
        handler.SubscribeOnServer<ProbeMessage>(payload => received.Add("server"));
        handler.SubscribeOnClient<ProbeMessage>(payload => received.Add("client"));
        handler.SubscribeOnBoth<ProbeMessage>(payload => received.Add("both"));

        SetSide(role, isServer);
        broker.Publish(this, new ProbeMessage());
        gameThread.RunQueued();

        Assert.Equal(new[] { isServer ? "server" : "client", "both" }, received);
    }

    [Fact]
    public void Publish_RunsTheHandlerOnTheGameThread()
    {
        var handler = CreateHandler(isServer: true);
        int received = 0;
        handler.SubscribeOnServer<ProbeMessage>(payload => received++);

        broker.Publish(this, new ProbeMessage());

        Assert.Equal(0, received);
        Assert.Single(gameThread.Queued);

        gameThread.RunQueued();

        Assert.Equal(1, received);
    }

    [Fact]
    public void Publish_OptedOutOfTheGameThread_RunsTheHandlerOnThePublishingThread()
    {
        var handler = CreateHandler(isServer: true);
        int received = 0;
        handler.SubscribeOnServer<ProbeMessage>(payload => received++, runOnGameThread: false);

        broker.Publish(this, new ProbeMessage());

        Assert.Equal(1, received);
        Assert.Empty(gameThread.Queued);
    }

    // A capturing lambda handed straight to the broker is collected and silently stops being called.
    [Fact]
    public void Publish_AfterGarbageCollection_StillCallsACapturingLambda()
    {
        var handler = CreateHandler(isServer: true);
        SubscribeCapturingLambda(handler, received);
        Collect();

        broker.Publish(this, new ProbeMessage());
        gameThread.RunQueued();

        Assert.Equal(new[] { "lambda" }, received);
        GC.KeepAlive(handler);
    }

    [Fact]
    public void Dispose_DropsEverySubscriptionAndCallsOnDisposeOnce()
    {
        var handler = CreateHandler(isServer: true);
        int received = 0;
        handler.SubscribeOnServer<ProbeMessage>(payload => received++);
        handler.SubscribeOnBoth<OtherProbeMessage>(payload => received++);

        handler.Dispose();
        broker.Publish(this, new ProbeMessage());
        broker.Publish(this, new OtherProbeMessage());

        Assert.Empty(gameThread.Queued);
        Assert.Equal(0, received);
        Assert.Equal(1, handler.DisposeCount);
    }

    [Fact]
    public void Unsubscribe_DropsOnlyThatHandler()
    {
        var handler = CreateHandler(isServer: true);
        handler.SubscribeOnServer<ProbeMessage>(RecordDropped);
        handler.SubscribeOnServer<ProbeMessage>(payload => received.Add("kept"));

        // A method group makes a new delegate each time, as a handler unsubscribing its own method does
        handler.DropSubscription<ProbeMessage>(RecordDropped);
        broker.Publish(this, new ProbeMessage());
        gameThread.RunQueued();

        Assert.Equal(new[] { "kept" }, received);
    }

    private void RecordDropped(MessagePayload<ProbeMessage> payload) => received.Add("dropped");

    private ProbeHandler CreateHandler(bool isServer)
    {
        var role = new Mock<ICoopRole>();
        SetSide(role, isServer);
        return new ProbeHandler(broker, role.Object, gameThread);
    }

    private static void SetSide(Mock<ICoopRole> role, bool isServer)
    {
        role.Setup(r => r.IsServer).Returns(isServer);
        role.Setup(r => r.IsClient).Returns(!isServer);
    }

    // Subscribes from its own stack frame so only the handler can keep the lambda's closure alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SubscribeCapturingLambda(ProbeHandler handler, List<string> received)
    {
        handler.SubscribeOnServer<ProbeMessage>(payload => received.Add("lambda"));
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
