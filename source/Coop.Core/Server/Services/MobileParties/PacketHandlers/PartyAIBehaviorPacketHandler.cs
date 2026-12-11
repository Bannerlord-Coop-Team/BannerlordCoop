using Common;
using Common.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.PacketHandlers;
using Coop.Core.Server.Services.MobileParties.Messages;
using Coop.Core.Server.Services.MobileParties.Packets;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Messages.Behavior;
using LiteNetLib;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Core.Server.Services.MobileParties.PacketHandlers;

/// <summary>
/// Handles incoming <see cref="RequestMobilePartyBehaviorPacket"/>
/// </summary>
internal class RequestMobilePartyBehaviorPacketHandler : IPacketHandler
{
    // Coalescer channel for per-party behavior updates; only the latest behavior per party is sent each tick.
    private const string PartyBehaviorUpdateChannel = "PartyBehaviorUpdate";

    // Resend an otherwise redundant update this often, so a client that drifted re-applies the order.
    internal static readonly TimeSpan RedundantUpdateHeartbeat = TimeSpan.FromSeconds(10);

    private readonly Dictionary<uint, (NetworkPartyBehaviorUpdateData Data, long Timestamp)> lastSent =
        new Dictionary<uint, (NetworkPartyBehaviorUpdateData, long)>();
    private readonly List<uint> expiredParties = new List<uint>();
    private long lastPrune = Stopwatch.GetTimestamp();

    public PacketType PacketType => PacketType.RequestUpdatePartyBehavior;

    private readonly IPacketManager packetManager;
    private readonly ISendCoalescer coalescer;
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IPartyBehaviorWireMapper wireMapper;

    public RequestMobilePartyBehaviorPacketHandler(
        IPacketManager packetManager,
        ISendCoalescer coalescer,
        IMessageBroker messageBroker,
        INetwork network,
        IPartyBehaviorWireMapper wireMapper)
    {
        this.packetManager = packetManager;
        this.coalescer = coalescer;
        this.messageBroker = messageBroker;
        this.network = network;
        this.wireMapper = wireMapper;
        packetManager.RegisterPacketHandler(this);

        messageBroker.Subscribe<PartyBehaviorUpdated>(Handle_PartyBehaviorUpdated);
    }

    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);

        messageBroker.Unsubscribe<PartyBehaviorUpdated>(Handle_PartyBehaviorUpdated);
    }

    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        RequestMobilePartyBehaviorPacket convertedPacket = (RequestMobilePartyBehaviorPacket)packet;

        GameThread.RunSafe(() =>
        {
            if (!wireMapper.TryFromNetwork(convertedPacket.BehaviorUpdateData, out var data)) return;

            messageBroker.Publish(this, new UpdatePartyBehavior(ref data, alreadyOnGameThread: true));
        }, context: nameof(RequestMobilePartyBehaviorPacketHandler));
    }

    private void Handle_PartyBehaviorUpdated(MessagePayload<PartyBehaviorUpdated> payload)
    {
        var data = payload.What.BehaviorUpdateData;

        // Coalesce per party: repeated behavior changes to one party collapse into a single latest-wins send per tick.
        if (!wireMapper.TryToNetwork(data, out var networkData)) return;

        long now = Stopwatch.GetTimestamp();
        PruneExpired(now);
        if (lastSent.TryGetValue(networkData.MobilePartyId, out var previous) &&
            IsRedundantUpdate(previous.Data, networkData, StopwatchElapsed(previous.Timestamp, now)))
            return;
        lastSent[networkData.MobilePartyId] = (networkData, now);

        var key = new CoalesceKey(PartyBehaviorUpdateChannel, networkData.MobilePartyId);
        coalescer.Enqueue(key, new LatestWinsPayload(new NetworkUpdatePartyBehavior(networkData)));

        if (data.ForcePosition)
            coalescer.FlushInstance(key.InstanceId, network);
    }

    // An entry past the heartbeat never suppresses a send, so dropping it changes nothing and frees destroyed parties.
    private void PruneExpired(long now)
    {
        if (StopwatchElapsed(lastPrune, now) < RedundantUpdateHeartbeat) return;
        lastPrune = now;

        foreach (var entry in lastSent)
        {
            if (StopwatchElapsed(entry.Value.Timestamp, now) >= RedundantUpdateHeartbeat)
                expiredParties.Add(entry.Key);
        }

        foreach (var partyId in expiredParties)
            lastSent.Remove(partyId);
        expiredParties.Clear();
    }

    private static TimeSpan StopwatchElapsed(long from, long to) =>
        TimeSpan.FromSeconds((double)(to - from) / Stopwatch.Frequency);

    /// <summary>
    /// Whether an update re-sends an order clients already have. Clients simulate a moving party themselves and only
    /// take its server position while it holds, so a new position alone is redundant outside <see cref="MoveModeType.Hold"/>.
    /// In <see cref="MoveModeType.Party"/> they also follow the target each frame, so its chase points are redundant too.
    /// </summary>
    internal static bool IsRedundantUpdate(
        NetworkPartyBehaviorUpdateData previous,
        NetworkPartyBehaviorUpdateData next,
        TimeSpan sinceLastSend)
    {
        if (next.ForcePosition || next.ResetMovementToHold) return false;
        if (sinceLastSend >= RedundantUpdateHeartbeat) return false;

        bool isHolding = next.PartyMoveMode == MoveModeType.Hold;
        if (previous.PartyPosition != next.PartyPosition &&
            (isHolding || previous.PartyPosition.IsOnLand != next.PartyPosition.IsOnLand))
            return false;

        if (next.PartyMoveMode != MoveModeType.Party &&
            (previous.BestTargetPoint != next.BestTargetPoint ||
             previous.MoveTargetPoint != next.MoveTargetPoint ||
             previous.TargetPosition != next.TargetPosition))
            return false;

        return previous.MobilePartyId == next.MobilePartyId &&
            previous.NewAiBehavior == next.NewAiBehavior &&
            previous.InteractablePointId == next.InteractablePointId &&
            previous.DefaultBehavior == next.DefaultBehavior &&
            previous.DesiredAiNavigationType == next.DesiredAiNavigationType &&
            previous.OriginControllerId == next.OriginControllerId &&
            previous.TargetPartyId == next.TargetPartyId &&
            previous.TargetSettlementId == next.TargetSettlementId &&
            previous.IsTargetingPort == next.IsTargetingPort &&
            previous.PartyMoveMode == next.PartyMoveMode &&
            previous.MoveTargetPartyId == next.MoveTargetPartyId &&
            previous.IsInteractableAnchor == next.IsInteractableAnchor &&
            previous.IsCurrentlyAtSea == next.IsCurrentlyAtSea &&
            previous.IsInteractableWreckage == next.IsInteractableWreckage;
    }
}
