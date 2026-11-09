using Common.Messaging;

namespace Coop.Api;

/// <summary>Sends messages between the server and clients. Messages must be <c>[ProtoContract]</c> types.</summary>
public interface ICoopNetwork
{
    /// <summary>On the server, sends to every client. On a client, sends to the server.</summary>
    void SendAll(IMessage message);

    /// <summary>
    /// Replies to the machine that sent a received message. Pass that message's payload <see cref="MessagePayload{T}.Who"/>
    /// as <paramref name="sender"/>.
    /// </summary>
    void SendTo(object sender, IMessage message);
}
