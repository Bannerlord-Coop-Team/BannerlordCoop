using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Session;
using Common.PacketHandlers;

namespace Missions;

/// <summary>
/// The <see cref="INetwork"/> used inside a mission (battles, arenas, taverns, board games).
/// Distinguishes the mission-scoped P2P network from any other <see cref="INetwork"/> so mission
/// services bind to it explicitly.
/// </summary>
public interface IBattleNetwork
{
    void ConnectToInstance(string instanceId);
    void Start();
    void Stop();
    void Send(string controllerId, IPacket packet);
    /// <summary>Send an already serialized packet to one mission controller.</summary>
    void Send(string controllerId, IPacket packet, byte[] serializedPacket);
    void SendAll(IPacket packet);
    /// <summary>Broadcast an already serialized packet without repeating size-test serialization.</summary>
    void SendAll(IPacket packet, byte[] serializedPacket);
    void SendAllBut(string controllerId, IPacket packet);
    void Send(string controllerId, IMessage message);
    void SendAll(IMessage message);
    void SendAllBut(string controllerId, IMessage message);
    /// <summary>Largest inner unreliable payload safe for one controller's direct or relay route.</summary>
    int GetMaxUnreliablePayloadBytes(string controllerId);
    /// <summary>Largest inner unreliable payload safe for every current viable direct or relay route.</summary>
    int GetMaxUnreliablePayloadBytes();
    /// <summary>Reads one controller's direct or Steam-bridged route health; false for a relay route, which has no reading.</summary>
    bool TryGetRouteHealth(string controllerId, out RouteHealth health);
}
