using Coop.Api.Messaging;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Coop.Core.Server.Services.MobileParties;

/// <summary>Tracks repeated approaches and explanations. Every refusal still gets a rejection reply.</summary>
public interface ISettlementRejectionTracker : IDisposable
{
    bool IsFirstRefusalOnApproach(uint partyId, uint settlementId);
    void ClearApproach(uint partyId);
    bool ShouldSend(uint partyId, uint settlementId, string reason);
}

/// <summary>Tracks each party's last refused approach, and the last explanation sent for each party, settlement and reason, until expiry or party destruction.</summary>
internal class SettlementRejectionTracker : ISettlementRejectionTracker
{
    // A client whose party is ahead of the server's copy retries until the copy catches up, so each reason is shown once per interval instead of on every retry.
    internal static readonly long RepeatedRejectionMessageTicks = Stopwatch.Frequency * 10L;

    // Must stay longer than the client's RejectedEntryRetryTicks, otherwise every retry counts as a first refusal.
    internal static readonly long FreshApproachTicks = Stopwatch.Frequency * 10L;

    private readonly Dictionary<uint, (uint SettlementId, long RejectedAt)> lastRefusedApproach = new();
    private readonly Dictionary<(uint PartyId, uint SettlementId, string Reason), long> lastRejectionMessageSentAt = new();
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;

    internal Func<long> Timestamp { get; set; } = Stopwatch.GetTimestamp;

    public SettlementRejectionTracker(IMessageBroker messageBroker, IObjectManager objectManager)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;

        messageBroker.Subscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public bool IsFirstRefusalOnApproach(uint partyId, uint settlementId)
    {
        long now = Timestamp();
        // A long enough gap counts as a fresh approach after riding away.
        bool first = !lastRefusedApproach.TryGetValue(partyId, out var last) ||
            last.SettlementId != settlementId || now - last.RejectedAt >= FreshApproachTicks;
        lastRefusedApproach[partyId] = (settlementId, now);
        return first;
    }

    public void ClearApproach(uint partyId) => lastRefusedApproach.Remove(partyId);

    public bool ShouldSend(uint partyId, uint settlementId, string reason)
    {
        long now = Timestamp();
        ForgetSentRejections(entry => now - entry.Value >= RepeatedRejectionMessageTicks);

        var key = (partyId, settlementId, reason);
        if (lastRejectionMessageSentAt.ContainsKey(key)) return false;

        lastRejectionMessageSentAt[key] = now;
        return true;
    }

    // A re-registered party gets its retired handle back, so it must not inherit the old party's quiet period.
    private void Handle_MobilePartyDestroyed(MessagePayload<MobilePartyDestroyed> payload)
    {
        if (objectManager.TryGetHandle(payload.What.MobileParty, out var handle))
        {
            ClearApproach(handle);
            ForgetSentRejections(entry => entry.Key.PartyId == handle);
        }
    }

    private void ForgetSentRejections(
        Func<KeyValuePair<(uint PartyId, uint SettlementId, string Reason), long>, bool> match)
    {
        foreach (var entry in lastRejectionMessageSentAt.Where(match).ToList())
            lastRejectionMessageSentAt.Remove(entry.Key);
    }
}
