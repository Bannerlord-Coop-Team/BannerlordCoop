using ProtoBuf;
using System;

namespace Coop.Api.Messaging
{
    /// <summary>A published message and where it came from, as a subscriber receives it.</summary>
    [Serializable]
    [ProtoContract(SkipConstructor = true)]
    public sealed record MessagePayload<T> where T : IMessage
    {
        /// <summary>
        /// The source passed to <see cref="IMessageBroker.Publish{T}"/>. For a message received from the network it's the
        /// sending machine, which <see cref="Coop.Api.ICoopNetwork.SendTo"/> takes to reply.
        /// </summary>
        public object Who { get; set; }
        /// <summary>The message itself.</summary>
        [ProtoMember(1)]
        public T What { get; }
        /// <summary>When the payload was created, in UTC.</summary>
        [ProtoMember(2)]
        public DateTime When { get; }

        /// <summary>Wraps <paramref name="payload"/>, sent by <paramref name="source"/>, stamped with the current UTC time.</summary>
        public MessagePayload(object source, T payload)
        {
            Who = source; What = payload; When = DateTime.UtcNow;
        }

        private MessagePayload(object who, object what, DateTime when)
        {
            Who = who;
            What = (T)what;
            When = when;
        }

        /// <summary>Widens the payload to any message type, keeping its source and time.</summary>
        public static implicit operator MessagePayload<IMessage>(MessagePayload<T> payload)
        {
            return new MessagePayload<IMessage>(payload.Who, payload.What, payload.When);
        }

        /// <summary>Narrows a payload back to <typeparamref name="T"/>; throws when its message is another type.</summary>
        public static explicit operator MessagePayload<T>(MessagePayload<IMessage> payload)
        {
            return new MessagePayload<T>(payload.Who, payload.What, payload.When);
        }
    }
}
