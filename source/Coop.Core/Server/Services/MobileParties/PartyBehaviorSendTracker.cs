using Common.Messaging;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Core.Server.Services.MobileParties;

/// <summary>Skips server party behavior updates that re-send an order clients already have.</summary>
public interface IPartyBehaviorSendTracker : IDisposable
{
    bool ShouldSend(NetworkPartyBehaviorUpdateData data);
}

internal class PartyBehaviorSendTracker : IPartyBehaviorSendTracker
{
    // Resend an otherwise redundant update this often, so a client that drifted re-applies the order.
    internal static readonly TimeSpan RedundantUpdateHeartbeat = TimeSpan.FromSeconds(10);

    private readonly Dictionary<uint, (NetworkPartyBehaviorUpdateData Data, long Timestamp)> lastSent =
        new Dictionary<uint, (NetworkPartyBehaviorUpdateData, long)>();
    private readonly List<uint> expiredParties = new List<uint>();
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly Func<long> timestamp;
    private long lastPrune;

    public PartyBehaviorSendTracker(IMessageBroker messageBroker, IObjectManager objectManager)
        : this(messageBroker, objectManager, Stopwatch.GetTimestamp) { }

    internal PartyBehaviorSendTracker(IMessageBroker messageBroker, IObjectManager objectManager, Func<long> timestamp)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.timestamp = timestamp;
        lastPrune = timestamp();

        messageBroker.Subscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public bool ShouldSend(NetworkPartyBehaviorUpdateData data)
    {
        long now = timestamp();
        PruneExpired(now);

        if (lastSent.TryGetValue(data.MobilePartyId, out var previous) &&
            Elapsed(previous.Timestamp, now) < RedundantUpdateHeartbeat &&
            IsRedundantUpdate(previous.Data, data))
            return false;

        lastSent[data.MobilePartyId] = (data, now);
        return true;
    }

    // A re-registered party gets its retired handle back, so its first update must not compare against the old one.
    private void Handle_MobilePartyDestroyed(MessagePayload<MobilePartyDestroyed> payload)
    {
        if (objectManager.TryGetHandle(payload.What.MobileParty, out var handle))
            lastSent.Remove(handle);
    }

    // An entry past the heartbeat never suppresses a send, so dropping it changes nothing.
    private void PruneExpired(long now)
    {
        if (Elapsed(lastPrune, now) < RedundantUpdateHeartbeat) return;
        lastPrune = now;

        foreach (var entry in lastSent)
        {
            if (Elapsed(entry.Value.Timestamp, now) >= RedundantUpdateHeartbeat)
                expiredParties.Add(entry.Key);
        }

        foreach (var partyId in expiredParties)
            lastSent.Remove(partyId);
        expiredParties.Clear();
    }

    private static TimeSpan Elapsed(long from, long to) =>
        TimeSpan.FromSeconds((double)(to - from) / Stopwatch.Frequency);

    /// <summary>
    /// Whether an update re-sends an order clients already have. Clients simulate a moving party themselves and only
    /// take its server position while it holds or when it crosses between land and sea, so a new position alone is redundant otherwise.
    /// In <see cref="MoveModeType.Party"/> they also follow the target each frame, so its chase points are redundant too.
    /// </summary>
    internal static bool IsRedundantUpdate(NetworkPartyBehaviorUpdateData previous, NetworkPartyBehaviorUpdateData next)
    {
        if (next.ForcePosition || next.ResetMovementToHold) return false;

        var comparable = next;
        bool isHolding = next.PartyMoveMode == MoveModeType.Hold;
        if (!isHolding && previous.PartyPosition.IsOnLand == next.PartyPosition.IsOnLand)
            comparable.PartyPosition = previous.PartyPosition;

        if (next.PartyMoveMode == MoveModeType.Party)
        {
            comparable.BestTargetPoint = previous.BestTargetPoint;
            comparable.MoveTargetPoint = previous.MoveTargetPoint;
            comparable.TargetPosition = previous.TargetPosition;
        }

        return previous.Equals(comparable);
    }
}
