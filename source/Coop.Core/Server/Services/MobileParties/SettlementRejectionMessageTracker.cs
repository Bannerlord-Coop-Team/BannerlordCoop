using Coop.Api.Messaging;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Coop.Core.Server.Services.MobileParties;

/// <summary>Decides whether a refusal's information message is shown again; the NetworkSettlementEncounterRejected reply is always sent.</summary>
public interface ISettlementRejectionMessageTracker : IDisposable
{
    bool ShouldSend(uint partyId, uint settlementId, string reason);
}

/// <summary>Tracks the last explanation sent for each party, settlement and reason until expiry or party destruction.</summary>
internal class SettlementRejectionMessageTracker : ISettlementRejectionMessageTracker
{
    // A client whose party is ahead of the server's copy retries until the copy catches up, so each reason is shown once per interval instead of on every retry.
    internal static readonly long RepeatedRejectionMessageTicks = Stopwatch.Frequency * 10L;

    private readonly Dictionary<(uint PartyId, uint SettlementId, string Reason), long> lastRejectionMessageSentAt = new();
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;

    internal Func<long> Timestamp { get; set; } = Stopwatch.GetTimestamp;

    public SettlementRejectionMessageTracker(IMessageBroker messageBroker, IObjectManager objectManager)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;

        messageBroker.Subscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MobilePartyDestroyed>(Handle_MobilePartyDestroyed);
    }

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
            ForgetSentRejections(entry => entry.Key.PartyId == handle);
    }

    private void ForgetSentRejections(
        Func<KeyValuePair<(uint PartyId, uint SettlementId, string Reason), long>, bool> match)
    {
        foreach (var entry in lastRejectionMessageSentAt.Where(match).ToList())
            lastRejectionMessageSentAt.Remove(entry.Key);
    }
}
