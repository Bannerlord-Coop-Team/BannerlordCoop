using System;

namespace Coop.Api.Messaging;

/// <summary>
/// Publishes messages to their subscribers, and is how a handler hears about local events and received network messages.
/// </summary>
public interface IMessageBroker : IDisposable
{
    /// <summary>
    /// Calls every subscriber of <typeparamref name="T"/> on this thread before returning, with <paramref name="source"/>
    /// as the payload's <see cref="MessagePayload{T}.Who"/>. A subscriber's exception is logged, not thrown.
    /// </summary>
    void Publish<T>(object source, T message) where T : IMessage;

    /// <summary>
    /// Calls <paramref name="subscription"/> for each <typeparamref name="T"/> published. Messages received from the network
    /// arrive on the network thread, so game code belongs in <see cref="Coop.Api.ICoopGameThread.RunSafe"/>.
    /// The broker holds <paramref name="subscription"/> weakly, so pass a method of an object that stays alive, such as
    /// the handler itself. A lambda that captures variables, or a static method, is dropped and stops being called.
    /// </summary>
    void Subscribe<T>(Action<MessagePayload<T>> subscription) where T : IMessage;

    /// <summary>Stops calling <paramref name="subscription"/>. Pass the same method given to <see cref="Subscribe{T}"/>.</summary>
    void Unsubscribe<T>(Action<MessagePayload<T>> subscription) where T : IMessage;
}
