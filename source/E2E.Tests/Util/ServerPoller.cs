using Common;
using Common.Messaging;
using E2E.Tests.Environment.Instance;
using LiteNetLib;
using System.Runtime.ExceptionServices;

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

    /// <summary>Drains the request and holds its game-thread action on the specified message until the poller exits.</summary>
    public static ServerPoller ReceiveHeldOn<TRequest, THold>(EnvironmentInstance server, NetPeer peer, TRequest request)
        where TRequest : IMessage
        where THold : IMessage =>
        ReceiveHeldOn<TRequest, THold>(server, peer, request, static () => { });

    /// <summary>Runs an observation while the game thread is held after the poller exits.</summary>
    public static ServerPoller ReceiveHeldOn<TRequest, THold>(EnvironmentInstance server, NetPeer peer, TRequest request,
        Action whileHeld)
        where TRequest : IMessage
        where THold : IMessage
    {
        ServerPoller? poller = null;
        var exitedWhileHeld = false;
        ExceptionDispatchInfo? observationFailure = null;
        void Hold(MessagePayload<THold> _)
        {
            exitedWhileHeld = poller!.TryJoin(WaitTimeout);
            if (!exitedWhileHeld) return;

            try
            {
                whileHeld();
            }
            catch (Exception exception)
            {
                // GameThread.RunSafe catches callback failures, so report the first after draining.
                observationFailure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        var broker = server.Resolve<IMessageBroker>();
        broker.Subscribe<THold>(Hold);
        try
        {
            poller = Receive(server, peer, request);
            DrainNext(server);
        }
        catch (Exception drainFailure) when (observationFailure != null)
        {
            throw new AggregateException(observationFailure.SourceException, drainFailure);
        }
        finally
        {
            broker.Unsubscribe<THold>(Hold);
        }

        Assert.True(exitedWhileHeld, "the poller did not exit while the game-thread action was held");
        observationFailure?.Throw();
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
