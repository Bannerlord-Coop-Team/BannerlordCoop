using Common.BattleBenchmark;
using Common.Logging;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System;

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
    private readonly ILogger logger;

    // Relay and membership traffic arrive on the network poller. The game thread can end the mission during either.
    private readonly object gate = new();
    private readonly HeldRelayPayloads held;
    private readonly RelayEntryBarrier entryBarrier;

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
        this.logger = logger;
        held = new HeldRelayPayloads(logger, getUtcNow);
        entryBarrier = new RelayEntryBarrier(logger);

        packetManager.RegisterPacketHandler(this);
        missionContext.InstanceEnded += Handle_InstanceEnded;
        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Subscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Subscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
    }

    // Unregisters every subscription, discards whatever is still held and logs any uncounted pre-barrier drops.
    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
        missionContext.InstanceEnded -= Handle_InstanceEnded;
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEntered);
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        messageBroker.Unsubscribe<MissionPeerLeft>(Handle_MissionPeerLeft);
        messageBroker.Unsubscribe<MissionPeerDisconnected>(Handle_MissionPeerDisconnected);
        lock (gate)
        {
            held.DropAll("the relay handler was disposed");
            entryBarrier.FlushDrops();
        }
    }

    // Dispatches a member's payload or holds a non-member's reliable one; the relay channel is not ordered against the
    // membership messages, so a sender's traffic can beat its announced entry.
    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        var relay = (RelayPacket)packet;
        if (relay.IsEntryBarrier)
        {
            // Accept admits this visit's barrier and ignores one echoing an earlier visit.
            lock (gate)
            {
                entryBarrier.Accept(relay.Generation, missionContext.Generation, relay.InstanceId);
            }
            return;
        }

        if (missionContext.IsUpdateStreamIncomplete(relay.ControllerId)) return;

        lock (gate)
        {
            // Read once, so a local leave after this check cannot stamp an earlier entry's relay with the new generation.
            int generation = missionContext.Generation;
            if (relay.QueuesBehindEntryBarrier && !entryBarrier.TryPass(generation, relay.ControllerId, relay.InstanceId))
                return;

            var credentials = missionContext.GetPeerCredentials(relay.ControllerId, relay.InstanceId);
            if (relay.SourceCredential != Guid.Empty && relay.SourceCredential == credentials.Previous) return;
            if (!credentials.Current.HasValue || !relay.MatchesCredential(credentials.Current.Value))
            {
                if (relay.DeliveryMethod.IsReliable())
                    held.Hold(peer, relay, generation);
                return;
            }
        }

        // Outside the lock, because dispatching publishes and re-enters handlers that take the gate.
        Dispatch(peer, relay.Payload);
    }

    // Defers releasing an entering sender's held payloads to Handle_MissionPeerEnteredLast, which runs after every
    // other subscriber of the same publish.
    private void Handle_MissionPeerEntered(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        lock (gate)
        {
            if (!held.IsHolding(payload.What.ControllerId) ||
                entryBarrier.IsOtherInstance(missionContext.Generation, payload.What.InstanceId)) return;
        }

        messageBroker.Subscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
    }

    // Relies on the production MessageBroker handing a subscription added during a publish that same publish, so this
    // runs after every other subscriber applied the entry (e.g. cleared the sender's withdrawal) and the released
    // payloads queue behind that game-thread work.
    private void Handle_MissionPeerEnteredLast(MessagePayload<NetworkMissionPeerEntered> payload)
    {
        messageBroker.Unsubscribe<NetworkMissionPeerEntered>(Handle_MissionPeerEnteredLast);
        ReleaseHeld(payload.What);
    }

    // Drops a sender's held payloads when it leaves.
    private void Handle_MissionPeerLeft(MessagePayload<MissionPeerLeft> payload) =>
        DropDeparted(payload.What.ControllerId, payload.What.InstanceId);

    // Drops a sender's held payloads when it disconnects, as for a graceful leave.
    private void Handle_MissionPeerDisconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        DropDeparted(payload.What.ControllerId, payload.What.InstanceId);

    private void Handle_InstanceEnded()
    {
        lock (gate) held.DropAll("the local client left the mission");
    }

    // The next visit's spawn can beat this departure on the relay channel.
    private void DropDeparted(string sender, string instanceId)
    {
        lock (gate)
        {
            var credentials = missionContext.GetPeerCredentials(sender, instanceId);
            held.Take(sender, instanceId, credentials.Previous, missionContext.Generation, out _);
        }
    }

    // Dispatches the sender's unexpired held payloads for this visit, so an expired or earlier visit's hold never applies.
    private void ReleaseHeld(NetworkMissionPeerEntered entered)
    {
        string sender = entered.ControllerId;
        HeldRelayPayloads.HeldPayload[] released;
        int generation;
        lock (gate)
        {
            generation = missionContext.Generation;
            released = held.Take(sender, entered.InstanceId, entered.PeerCredential, generation, out bool incomplete);
            if (incomplete)
            {
                missionContext.MarkUpdateStreamIncomplete(sender, generation);
                logger.Warning("An ordered relay from {Sender} was lost before its mission entry was confirmed", sender);
                return;
            }
        }

        foreach (var payload in released)
        {
            if (missionContext.Generation != generation || missionContext.IsUpdateStreamIncomplete(sender)) break;

            try
            {
                Dispatch(payload.Peer, payload.Relay.Payload);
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
