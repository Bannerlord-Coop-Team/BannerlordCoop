using Common;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using LiteNetLib;

namespace E2E.Tests.Util;

/// <summary>Delivers a server request on a poller thread while the test drives the game thread.</summary>
internal sealed class ServerPoller
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HeldDeadline = TimeSpan.FromSeconds(2);
    private readonly Thread thread;
    private Exception? failure;

    private ServerPoller(Action receive)
    {
        thread = new Thread(() =>
        {
            try { receive(); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.Start();
    }

    public static ServerPoller Receive<T>(EnvironmentInstance instance, NetPeer peer, T message) where T : IMessage
    {
        var broker = instance.Resolve<IMessageBroker>();
        return new ServerPoller(() => broker.Publish(peer, message));
    }

    /// <summary>Drains the request and holds its game-thread action on THold until the poller exits.</summary>
    public static ServerPoller ReceiveHeldOn<TRequest, THold>(EnvironmentInstance server, NetPeer peer, TRequest request)
        where TRequest : IMessage
        where THold : IMessage
    {
        ServerPoller? poller = null;
        var exitedWhileHeld = false;
        // Hold runs inside DrainNext, after Receive has assigned poller.
        void Hold(MessagePayload<THold> _) => exitedWhileHeld = poller!.TryJoin();

        var broker = server.Resolve<IMessageBroker>();
        broker.Subscribe<THold>(Hold);
        // The poller's wait starts when it queues the action, so a short deadline could expire before DrainNext claims it.
        // The longest active limit wins, and the held poller still times out on it, within TryJoin's wait.
        using var claimMargin = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), HeldDeadline);
        try
        {
            poller = Receive(server, peer, request);
            DrainNext(server);
        }
        finally
        {
            broker.Unsubscribe<THold>(Hold);
        }

        Assert.True(exitedWhileHeld, "the poller did not exit while the game-thread action was held");
        return poller;
    }

    public static IDisposable LimitDeadline() =>
        GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));

    public static void DrainNext(EnvironmentInstance instance)
    {
        Assert.True(SpinWait.SpinUntil(() => instance.PendingGameThreadActionCount > 0, WaitTimeout),
            "the poller queued no game-thread action");
        GameThread.Instance.Update(TimeSpan.Zero);
    }

    public bool TryJoin() => thread.Join(WaitTimeout);

    public void AssertTimedOut()
    {
        Assert.True(TryJoin(), "the poller did not give up after the blocking timeout");
        Assert.IsType<TimeoutException>(failure?.GetBaseException());
    }

    public void AssertReturned()
    {
        Assert.True(TryJoin(), "the poller did not return");
        Assert.Null(failure);
    }
}
