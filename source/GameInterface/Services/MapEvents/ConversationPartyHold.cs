using GameInterface.Services.ObjectManager;
using GameInterface.Localization;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// Applies and reverts the server-side hold on an AI party that is in a conversation/encounter with a player,
/// keeping the bookkeeping in <see cref="ConversationPartyTracker"/> and the party's AI state in step.
/// </summary>
/// <remarks>
/// Holding stops a roaming party's current movement and freezes its
/// decision making (<see cref="MobilePartyAi.DisableAi"/>) so it stays in place while campaign time keeps running
/// for the other players. Besiegers retain their siege movement state because the camp already keeps them stationary.
/// Parties following a scripted settlement route keep their destination during the hold.
/// <c>MobilePartyAi._isDisabled</c> is dynamically synced, so clients see the held state too. A party whose AI was
/// already disabled (e.g. by a quest) is tracked but left untouched. All methods must run on the game's main thread.
/// </remarks>
internal static class ConversationPartyHold
{
    private static readonly TimeSpan BlockedMessageCooldown = TimeSpan.FromSeconds(5);

    private static DateTime lastInteractionBlockedMessageUtc = DateTime.MinValue;
    private static DateTime lastPlayerUnavailableMessageUtc = DateTime.MinValue;

    /// <summary>
    /// Shows the local player why their interaction with an engaged party did nothing, at most once per cooldown
    /// so the per-frame blocked checks do not flood the message log. Must run on the game's main thread.
    /// </summary>
    public static void ShowInteractionBlockedMessage()
    {
        var partyBusy = new TextObject("{=str_coop_encounter_party_busy_with_player}You cannot interact with the party while another player is interacting with it");
        ShowBlockedMessage(ref lastInteractionBlockedMessageUtc, partyBusy);
    }

    /// <summary>Shows the local player that the targeted player cannot currently be spoken to.</summary>
    public static void ShowPlayerUnavailableMessage()
    {
        var playerUnavailable = new TextObject("{=str_coop_encounter_player_unavailable}You cannot speak to this player right now");
        ShowBlockedMessage(ref lastPlayerUnavailableMessageUtc, playerUnavailable);
    }

    private static void ShowBlockedMessage(ref DateTime lastMessageUtc, TextObject message)
    {
        var now = DateTime.UtcNow;
        if (now - lastMessageUtc < BlockedMessageCooldown) return;
        lastMessageUtc = now;

        InformationText.Show(message);
    }

    /// <summary>
    /// Marks the party as engaged and holds it in place. The tracker refuses a party another player already holds,
    /// so a successful call means this engager owns it alone.
    /// </summary>
    public static bool TryEngage(
        ConversationPartyTracker tracker,
        object engagerKey,
        string engagerPartyId,
        MobileParty party,
        string partyId,
        bool engagerIsDefender,
        string requestId = null)
    {
        if (tracker == null || party == null) return false;

        var ai = party.Ai;
        var wasAiDisabled = ai?.IsDisabled != false;
        var preserveSettlementRoute = ai?.DoNotMakeNewDecisions == true && party.DefaultBehavior == AiBehavior.GoToSettlement;

        if (!tracker.TryBeginEngagement(
                engagerKey,
                engagerPartyId,
                partyId,
                wasAiDisabled,
                engagerIsDefender,
                requestId,
                preserveSettlementRoute))
            return false;

        if (wasAiDisabled) return true;

        HoldParty(party, preserveSettlementRoute);
        return true;
    }

    /// <summary>Stops the party in place and freezes its decisions for the conversation.</summary>
    private static void HoldParty(MobileParty party, bool preserveSettlementRoute)
    {
        var ai = party.Ai;
        StopMovement(party, preserveSettlementRoute);

        // Some parties can still choose a new behavior with their AI disabled.
        ai.DoNotMakeNewDecisions = true;
        ai.DisableAi();
    }

    /// <summary>Stops the party in place, keeping its settlement route when asked to.</summary>
    private static void StopMovement(MobileParty party, bool preserveSettlementRoute)
    {
        // A besieger is already stationary; SetMoveModeHold clears BesiegeSettlement and vanilla evicts it next tick.
        if (party.BesiegerCamp != null) return;

        if (!preserveSettlementRoute)
        {
            party.SetMoveModeHold();
            return;
        }

        // SetMoveModeHold clears the route's destination, so change only the short-term behavior.
        party.MoveTargetPoint = party.Position;
        party.Ai.SetAiBehavior(AiBehavior.Hold, null, party.Position);
    }

    /// <summary>Ends the given player's engagement and releases the held party, if any.</summary>
    public static void EndEngagement(ConversationPartyTracker tracker, object engagerKey)
        => EndEngagement(tracker, engagerKey, requestId: null, requireRequestIdMatch: false);

    /// <summary>Ends an engagement only when it is still owned by the supplied conversation request.</summary>
    public static void EndEngagement(
        ConversationPartyTracker tracker,
        object engagerKey,
        string requestId,
        bool requireRequestIdMatch)
    {
        if (tracker == null) return;

        if (!tracker.TryEndEngagement(
                engagerKey,
                out var engagement,
                out var shouldReleaseParty,
                requestId,
                requireRequestIdMatch))
            return;

        if (shouldReleaseParty)
            ReleaseParty(tracker.ObjectManager, engagement);
    }

    /// <summary>
    /// [Server] True when the target is held by or in a PvP conversation with a party other than the interactor, or is
    /// in an own-party conversation, which nobody may interrupt.
    /// </summary>
    public static bool IsInteractionBlocked(PartyBase targetParty, MobileParty interactor)
    {
        var tracker = ConversationPartyTracker.Instance;
        if (tracker == null || tracker.IsEmpty) return false;

        var targetMobileParty = targetParty?.MobileParty;
        if (targetMobileParty == null || targetMobileParty.MapEvent != null) return false;

        var objectManager = tracker.ObjectManager;
        if (objectManager == null) return false;
        if (!objectManager.TryGetId(targetParty, out var targetPartyId)) return false;

        string interactorId = null;
        if (interactor?.Party != null)
            objectManager.TryGetId(interactor.Party, out interactorId);

        // A held party belongs to exactly one player: the tracker now refuses a second engagement on
        // the same party, so only the holder may interact and everyone else is blocked. This used to
        // let every contender in a shared hostile encounter through, which meant two players could
        // each run the same one-shot outcome against one lord. Simultaneous attackers still converge
        // on one MapEvent - see ConversationRequestHandler, where the contender's retry is approved
        // once the holder has started the battle.
        if (tracker.TryGetEngagement(targetPartyId, out _))
            return !tracker.IsEngagerParty(targetPartyId, interactorId);

        // PvP conversation: only the partner (the other player in the conversation) may interact.
        if (tracker.TryGetPvpPartner(targetPartyId, out var partnerId))
            return interactorId != partnerId;

        return tracker.IsInOwnPartyConversation(targetPartyId);
    }

    /// <summary>True when the party is held in a player's conversation (and not already in a battle).</summary>
    public static bool IsInPlayerConversation(MobileParty party)
        => IsInPlayerConversation(ConversationPartyTracker.Instance, party);

    internal static bool IsInPlayerConversation(ConversationPartyTracker tracker, MobileParty party)
    {
        if (tracker == null || tracker.IsEmpty) return false;

        if (party?.Party == null || party.MapEvent != null) return false;

        var objectManager = tracker.ObjectManager;
        if (objectManager == null) return false;
        if (!objectManager.TryGetId(party.Party, out var partyId)) return false;

        return tracker.TryGetEngagement(partyId, out _) ||
            tracker.TryGetPvpPartner(partyId, out _) ||
            tracker.IsInOwnPartyConversation(partyId);
    }

    /// <summary>
    /// Queues the scripted settlement route to resume or lets the party rethink its behavior at the next hourly tick.
    /// Called on engagement end and by <see cref="ConversationPartyTracker.Dispose"/>.
    /// </summary>
    public static void ReleaseParty(IObjectManager objectManager, ConversationPartyTracker.Engagement engagement)
    {
        if (engagement.WasAiDisabled) return;
        if (objectManager == null) return;

        // The party may no longer resolve, e.g. it was destroyed in a battle the conversation escalated into.
        if (!objectManager.TryGetObject(engagement.PartyId, out PartyBase partyBase)) return;

        var ai = partyBase.MobileParty?.Ai;
        if (ai == null) return;

        ai.EnableAi();
        if (engagement.PreserveSettlementRoute)
        {
            // The route was already decision-locked before the conversation. Keep the lock and reapply the route.
            ai.ForceDefaultBehaviorUpdate();
            return;
        }

        ai.DoNotMakeNewDecisions = false;
        ai.RethinkAtNextHourlyTick = true;
    }
}
