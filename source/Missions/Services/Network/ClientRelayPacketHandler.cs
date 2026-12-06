using Common.BattleBenchmark;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System;
using System.Linq;

namespace Missions.Services.Network;

/// <summary>
/// Client side of the relay fallback: dispatches a payload the server forwarded from another mission member, holding a
/// reliable one until this client learned its sender joined, as the direct mesh holds an unannounced peer's traffic.
/// </summary>
public class ClientRelayPacketHandler : IPacketHandler
{
    private readonly IPacketManager packetManager;
    private readonly IMessagePacketHandler messagePacketHandler;
    private readonly IMessageBroker messageBroker;
    private readonly IMissionContext missionContext;
    private readonly ICommonSerializer serializer;
    private readonly IBattleBenchmarkRecorder battleBenchmark;
    private readonly Func<DateTime> getUtcNow;
    private readonly ILogger logger;

    // Relay and membership traffic both arrive on the network poller; the lock keeps Dispose safe beside it.
    private readonly object gate = new();
    private readonly HeldRelayPayloads held;
    // Mission generation of the last entry barrier; no real generation matches before the first.
    private int barrierGeneration = -1;
    // Relays dropped since the last barrier for being forwarded before this client's current entry.
    private int droppedBeforeBarrier;

    public PacketType PacketType => PacketType.Relay;

    // Resolved by Autofac with the real clock and logger.
    public ClientRelayPacketHandler(
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IMessageBroker messageBroker,
        IMissionContext missionContext,
        ICommonSerializer serializer,
        IBattleBenchmarkRecorder battleBenchmark)
        : this(
            packetManager,
            messagePacketHandler,
            messageBroker,
            missionContext,
            serializer,
            battleBenchmark,
            () => DateTime.UtcNow,
            LogManager.GetLogger<ClientRelayPacketHandler>())
    {
    }

    // Registers for relay packets and for the membership events that release or drop a sender's held payloads.
    internal ClientRelayPacketHandler(
        IPacketManager packetManager,
        IMessagePacketHandler messagePacketHandler,
        IMessageBroker messageBroker,
        IMissionContext missionContext,
        ICommonSerializer serializer,
        IBattleBenchmarkRecorder battleBenchmark,
        Func<DateTime> getUtcNow,
        ILogger logger)
    {
        this.packetManager = packetManager;
        this.messagePacketHandler = messagePacketHandler;
        this.messageBroker = messageBroker;
        this.missionContext = missionContext;
        this.serializer = serializer;
        this.battleBenchmark = battleBenchmark;
        this.getUtcNow = getUtcNow;
        this.logger = logger;
        held = new HeldRelayPayloads(logger);

        packetManager.RegisterPacketHandler(this);
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Subscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Subscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
    }

    // Unregisters every subscription and discards whatever is still held.
    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        messageBroker.Unsubscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Unsubscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
        lock (gate)
        {
            held.Clear();
        }
    }

    // Dispatches a member's payload behind its released holds, or holds a non-member's reliable payload; the relay
    // channel is not ordered against the membership messages, so a sender's traffic can beat its announced entry.
    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        var relay = (RelayPacket)packet;
        if (relay.IsEntryBarrier)
        {
            AcceptEntryBarrier(relay.InstanceId);
            return;
        }

        if (IsForwardedBeforeEntry()) return;

        string sender = relay.ControllerId;
        if (!missionContext.ControllersInMission.Contains(sender))
        {
            HoldUntilEntered(peer, relay);
            return;
        }

        // A sender that is a member again releases what it left held, so its order survives.
        ReleaseHeld(sender, relay.InstanceId);
        Dispatch(peer, relay.Payload);
    }

    // The relay channel is FIFO from the server, so relays after this barrier belong to this client's current entry.
    private void AcceptEntryBarrier(string instanceId)
    {
        int dropped;
        lock (gate)
        {
            barrierGeneration = missionContext.Generation;
            dropped = droppedBeforeBarrier;
            droppedBeforeBarrier = 0;
        }

        if (dropped > 0)
            logger.Warning("Dropped {Count} relay payload(s) forwarded before this client entered {InstanceId}",
                dropped, instanceId);
    }

    // Whether the relay was forwarded before this client's current entry, counting it as dropped if so.
    private bool IsForwardedBeforeEntry()
    {
        lock (gate)
        {
            if (barrierGeneration == missionContext.Generation) return false;

            droppedBeforeBarrier++;
            return true;
        }
    }

    // Holds a non-member's reliable payload until its entry applies; its unreliable traffic is dropped, as on the mesh.
    private void HoldUntilEntered(NetPeer peer, RelayPacket relay)
    {
        int generation = missionContext.Generation;
        lock (gate)
        {
            DateTime utcNow = getUtcNow();
            held.DropExpired(utcNow);
            if (relay.DeliveryMethod.IsReliable())
                held.Hold(relay.ControllerId,
                    new HeldRelayPayloads.HeldPayload(peer, relay.InstanceId, generation, relay.Payload, utcNow));
        }
    }

    // Defers releasing an entering sender's held payloads to Handle_MissionPeerEnteredLast, which runs after every
    // other subscriber of the same publish.
    private void Handle_MissionPeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        lock (gate)
        {
            if (!held.IsHolding(payload.What.ControllerId)) return;
        }

        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
    }

    // A subscription added during a publish joins it, so this runs after every other subscriber applied the entry
    // (e.g. cleared the sender's withdrawal) and the released payloads queue behind that game-thread work.
    private void Handle_MissionPeerEnteredLast(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        ReleaseHeld(payload.What.ControllerId, payload.What.InstanceId);
    }

    // Drops a sender's held payloads when it leaves. Its relays still in flight from before the leave can arrive after
    // this, and are released if it re-enters the same instance within HoldTimeout.
    private void Handle_MissionPeerLeft(MessagePayload<MissionPeerLeft> payload) =>
        DropDeparted(payload.What.ControllerId);

    // Drops a sender's held payloads when it disconnects, as for a graceful leave.
    private void Handle_MissionPeerDisconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        DropDeparted(payload.What.ControllerId);

    // Removes and logs a departed sender's held payloads.
    private void DropDeparted(string sender)
    {
        lock (gate)
        {
            held.DropSender(sender, "it left the mission");
        }
    }

    // Dispatches the sender's unexpired held payloads for this visit, so an expired or earlier visit's hold never applies.
    private void ReleaseHeld(string sender, string instanceId)
    {
        HeldRelayPayloads.HeldPayload[] released;
        lock (gate)
        {
            held.DropExpired(getUtcNow());
            released = held.Take(sender, instanceId, missionContext.Generation);
        }

        foreach (var payload in released)
        {
            try
            {
                Dispatch(payload.Peer, payload.Data);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to process a held relay payload from {Sender}", sender);
            }
        }
    }

    // Dispatches the forwarded payload exactly as if it had arrived on its own from the server.
    private void Dispatch(NetPeer peer, byte[] payload)
    {
        object received = serializer.Deserialize(payload);
        battleBenchmark.RecordPayloadReceived(received, payload.Length);

        if (received is IPacket packet)
            packetManager.HandleReceive(peer, packet);
        else if (received is IMessage message)
            messagePacketHandler.PublishEvent(peer, message);
        else
            logger.Error("Relayed payload deserialized to neither IPacket nor IMessage: {Type}", received?.GetType());
    }
}
