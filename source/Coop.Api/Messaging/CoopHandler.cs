using Coop.Api;
using System;
using System.Collections.Generic;

namespace Coop.Api.Messaging;

/// <summary>
/// Optional base for a handler. Each subscription runs on one side, on the game thread by default, stays alive as long as
/// the handler does, and is dropped on <see cref="Dispose"/>. Implement <see cref="IHandler"/> and call
/// <see cref="IMessageBroker.Subscribe{T}"/> directly when you need full control.
/// </summary>
public abstract class CoopHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly ICoopRole role;
    private readonly ICoopGameThread gameThread;

    // The broker holds subscriptions weakly, so this list is what keeps each wrapper alive
    private readonly List<(Delegate Handler, Action Unsubscribe)> subscriptions = new List<(Delegate, Action)>();
    private readonly object subscriptionsLock = new object();

    protected CoopHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread)
    {
        this.messageBroker = messageBroker;
        this.role = role;
        this.gameThread = gameThread;
    }

    /// <summary>
    /// Calls <paramref name="handler"/> for each <typeparamref name="T"/> published on the server. It runs inside
    /// <see cref="ICoopGameThread.RunSafe"/> unless <paramref name="runOnGameThread"/> is false, and may be a lambda that
    /// captures variables.
    /// </summary>
    protected void OnServer<T>(Action<MessagePayload<T>> handler, bool runOnGameThread = true) where T : IMessage
    {
        Subscribe(handler, runOnGameThread, () => role.IsServer);
    }

    /// <summary>As <see cref="OnServer{T}"/>, but on clients.</summary>
    protected void OnClient<T>(Action<MessagePayload<T>> handler, bool runOnGameThread = true) where T : IMessage
    {
        Subscribe(handler, runOnGameThread, () => role.IsClient);
    }

    /// <summary>As <see cref="OnServer{T}"/>, but on the server and on clients.</summary>
    protected void OnBoth<T>(Action<MessagePayload<T>> handler, bool runOnGameThread = true) where T : IMessage
    {
        Subscribe(handler, runOnGameThread, () => true);
    }

    /// <summary>Stops calling <paramref name="handler"/>. Pass the same delegate given to OnServer, OnClient or OnBoth.</summary>
    protected void Unsubscribe<T>(Action<MessagePayload<T>> handler) where T : IMessage
    {
        lock (subscriptionsLock)
        {
            for (int i = subscriptions.Count - 1; i >= 0; i--)
            {
                if (!subscriptions[i].Handler.Equals(handler)) continue;

                subscriptions[i].Unsubscribe();
                subscriptions.RemoveAt(i);
            }
        }
    }

    /// <summary>Drops every subscription, then calls <see cref="OnDispose"/>.</summary>
    public void Dispose()
    {
        lock (subscriptionsLock)
        {
            foreach (var subscription in subscriptions)
            {
                subscription.Unsubscribe();
            }

            subscriptions.Clear();
        }

        OnDispose();
    }

    /// <summary>Releases the handler's own resources. Its subscriptions are already dropped.</summary>
    protected virtual void OnDispose()
    {
    }

    // The side is checked per message, not at subscribe time, because E2E instances share one process and each one's role is only set while it runs
    private void Subscribe<T>(Action<MessagePayload<T>> handler, bool runOnGameThread, Func<bool> runsOnThisSide) where T : IMessage
    {
        Action<MessagePayload<T>> subscription = payload =>
        {
            if (!runsOnThisSide()) return;

            if (runOnGameThread) gameThread.RunSafe(() => handler(payload));
            else handler(payload);
        };

        lock (subscriptionsLock)
        {
            subscriptions.Add((handler, () => messageBroker.Unsubscribe(subscription)));
            messageBroker.Subscribe(subscription);
        }
    }
}
