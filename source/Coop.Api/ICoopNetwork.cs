using Coop.Api.Messaging;

namespace Coop.Api;

/// <summary>Sends messages between the server and clients. Messages must be <c>[ProtoContract]</c> types.</summary>
public interface ICoopNetwork
{
    /// <summary>On the server, sends to every client. A client sends with <see cref="SendToServer"/>.</summary>
    void SendAll(IMessage message);

    /// <summary>On a client, sends to the server. Throws on the server, which has no server to send to.</summary>
    void SendToServer(IMessage message);

    /// <summary>
    /// On the server, sends to every client except the one that sent a received message, such as when relaying it to
    /// the others. Pass that message's payload <see cref="MessagePayload{T}.Who"/> as <paramref name="sender"/>.
    /// Throws on a client, whose only peer is the server.
    /// </summary>
    void SendAllExcept(object sender, IMessage message);

    /// <summary>
    /// Replies to the machine that sent a received message. Pass that message's payload <see cref="MessagePayload{T}.Who"/>
    /// as <paramref name="sender"/>.
    /// </summary>
    void SendTo(object sender, IMessage message);

    /// <summary>
    /// On the server, sends to the client of the player who owns the hero. False when that player isn't connected.
    /// </summary>
    bool SendToPlayer(string heroId, IMessage message);
}
