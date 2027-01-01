using Coop.Api.Messaging;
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

    /// <summary>Sends the party's next update even if it matches the last one, because its owner changed its order locally.</summary>
    void Forget(uint mobilePartyId);
}

internal class PartyBehaviorSendTracker : IPartyBehaviorSendTracker
{
    // Resend an otherwise redundant update this often, so a client that drifted re-applies the order.
    internal static readonly TimeSpan RedundantUpdateHeartbeat = TimeSpan.FromSeconds(10);

    private readonly Dictionary<uint, (NetworkPartyBehaviorUpdateData Data, long Timestamp)> lastSent =
        new Dictionary<uint, (NetworkPartyBehaviorUpdateData, long)>();
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPartyPositionAuthority positionAuthority;
    private readonly Func<long> timestamp;

    public PartyBehaviorSendTracker(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPartyPositionAuthority positionAuthority)
        : this(messageBroker, objectManager, positionAuthority, Stopwatch.GetTimestamp) { }

    internal PartyBehaviorSendTracker(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPartyPositionAuthority positionAuthority,
        Func<long> timestamp)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.positionAuthority = positionAuthority;
        this.timestamp = timestamp;

        messageBroker.Subscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public bool ShouldSend(NetworkPartyBehaviorUpdateData data)
    {
        long now = timestamp();

        if (lastSent.TryGetValue(data.MobilePartyId, out var previous) &&
            Elapsed(previous.Timestamp, now) < RedundantUpdateHeartbeat &&
            IsRedundantUpdate(previous.Data, data))
            return false;

        lastSent[data.MobilePartyId] = (data, now);
        return true;
    }

    public void Forget(uint mobilePartyId) => lastSent.Remove(mobilePartyId);

    // A re-registered party gets its retired handle back, so its first update must not compare against the old one.
    private void Handle_MobilePartyDestroyed(MessagePayload<MobilePartyDestroyed> payload)
    {
        if (objectManager.TryGetHandle(payload.What.MobileParty, out var handle))
            lastSent.Remove(handle);
    }

    private static TimeSpan Elapsed(long from, long to) =>
        TimeSpan.FromSeconds((double)(to - from) / Stopwatch.Frequency);

    /// <summary>
    /// Whether an update re-sends an order clients already have. A new position alone is redundant unless
    /// <see cref="IPartyPositionAuthority"/> says clients take it. In <see cref="MoveModeType.Party"/> clients also
    /// follow the target each frame, so its chase points are redundant too.
    /// </summary>
    internal bool IsRedundantUpdate(NetworkPartyBehaviorUpdateData previous, NetworkPartyBehaviorUpdateData next)
    {
        if (next.ForcePosition || next.ResetMovementToHold) return false;

        // Copy next with the fields clients derive taken from previous, so Equals compares only the order.
        var comparable = next;
        bool isHolding = next.PartyMoveMode == MoveModeType.Hold;
        if (!positionAuthority.TakesServerPosition(isHolding, previous.PartyPosition, next.PartyPosition))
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
