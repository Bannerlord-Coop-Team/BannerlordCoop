using Common;
using Common.Messaging;
using E2E.Tests.Environment.Instance;
using LiteNetLib;

namespace E2E.Tests.Util;

/// <summary>Delivers a server request on a poller thread while the test drives the game thread.</summary>
internal sealed class ServerPoller
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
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

    public static IDisposable LimitDeadline() =>
        GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));

    public static void DrainNext(EnvironmentInstance instance)
    {
        Assert.True(SpinWait.SpinUntil(() => instance.PendingGameThreadActionCount > 0, WaitTimeout),
            "the poller queued no game-thread action");
        GameThread.Instance.Update(TimeSpan.Zero);
    }

    public bool TryJoin(TimeSpan timeout) => thread.Join(timeout);

    public void AssertTimedOut()
    {
        Assert.True(TryJoin(WaitTimeout), "the poller did not give up after the blocking timeout");
        Assert.IsType<TimeoutException>(failure?.GetBaseException());
    }

    public void AssertReturned()
    {
        Assert.True(TryJoin(WaitTimeout), "the poller did not return");
        Assert.Null(failure);
    }
}
