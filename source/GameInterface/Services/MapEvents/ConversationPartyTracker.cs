using Common;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Services.ObjectManager;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// Server-side registry of parties in a player's map conversation: AI parties held in an encounter with a player,
/// player pairs in a PvP conversation, and player parties talking to someone in their own party. Also remembers which server-detected deferrals were logged, so each is logged once per blocking conversation.
/// </summary>
/// <remarks>
/// One engagement per player and one player per target, so two players cannot apply the same one-shot outcome.
/// See <see cref="HoldsPartyOrItsArmy(object, string, string, string)"/>.
/// </remarks>
internal sealed class ConversationPartyTracker : IHandler
{
    /// <summary>
    /// DI-wired instance, statically accessible so (static) Harmony patches can reach it. Set on construction by
    /// the auto-activated handler registration.
    /// </summary>
    internal static ConversationPartyTracker Instance { get; private set; }

    private readonly object stateLock = new object();
    private readonly Dictionary<object, Engagement> engagements =
        new Dictionary<object, Engagement>(ReferenceObjectComparer.Instance);

    // Player-vs-player conversations: both player parties' ids -> the partner's id. Unlike an AI engagement no party
    // is held/AI-disabled; this just marks the two players unattackable by anyone but each other until the battle
    // map event forms (or the conversation ends).
    private readonly Dictionary<string, string> pvpPartnersByPartyId = new Dictionary<string, string>();

    // Defender party id <-> the defender client's peer, learned from NetworkPvpDefenderShown. The attacker peer is
    // tracked elsewhere (it sent the request); this lets a disconnecting defender be mapped back to its conversation.
    private readonly Dictionary<string, object> pvpPeerByPartyId = new Dictionary<string, object>();
    private readonly Dictionary<object, string> pvpPartyIdByPeer = new Dictionary<object, string>(ReferenceObjectComparer.Instance);

    // Player parties whose player is talking to someone in their own party, such as a companion grievance. Like a PvP
    // conversation nothing is held; the party just can't be interacted with until it ends.
    private readonly HashSet<string> ownPartyConversationPartyIds = new HashSet<string>();

    // Each player's party id -> the AI parties whose server-detected encounter with it was deferred and logged.
    // A player's entry drops when their engagement, PvP or own-party conversation ends, and a party leaves every entry when
    // its holder's engagement ends.
    private readonly Dictionary<string, HashSet<string>> loggedDeferralsByEngagerPartyId =
        new Dictionary<string, HashSet<string>>();

    private volatile bool isEmpty = true;
    private volatile bool pvpIsEmpty = true;
    private volatile bool ownPartyIsEmpty = true;
    private bool disposed;

    /// <summary>Lock-free fast path for per-frame guards: true when no AI engagements and no player conversations exist.</summary>
    public bool IsEmpty => isEmpty && pvpIsEmpty && ownPartyIsEmpty;

    /// <summary>
    /// Object manager shared with the engagement guards, so per-frame checks reuse the DI-wired instance instead
    /// of resolving it from the container on every call.
    /// </summary>
    internal IObjectManager ObjectManager { get; }

    public ConversationPartyTracker(IObjectManager objectManager)
    {
        ObjectManager = objectManager;
        Instance = this;
    }

    public void Dispose()
    {
        Engagement[] leftovers;
        lock (stateLock)
        {
            if (disposed) return;
            disposed = true;
            leftovers = engagements.Values.ToArray();
            engagements.Clear();
            pvpPartnersByPartyId.Clear();
            pvpPeerByPartyId.Clear();
            pvpPartyIdByPeer.Clear();
            ownPartyConversationPartyIds.Clear();
            loggedDeferralsByEngagerPartyId.Clear();
            isEmpty = true;
            pvpIsEmpty = true;
            ownPartyIsEmpty = true;
        }

        if (leftovers.Length > 0)
        {
            // The campaign can outlive this co-op session (the container is disposed on leaving the mode while the
            // game stays loaded), and MobilePartyAi._isDisabled is a saveable field that vanilla never re-enables on
            // its own - so any party still held here must be released now or it stays frozen forever.
            GameThread.RunSafe(() =>
            {
                foreach (var leftover in leftovers)
                    ConversationPartyHold.ReleaseParty(ObjectManager, leftover);
            },
                blocking: true,
                context: nameof(ConversationPartyTracker));
        }

        if (Instance == this) Instance = null;
    }

    /// <summary>A single player's engagement of an AI party.</summary>
    public readonly struct Engagement
    {
        /// <summary>Key of the engaging player (the requesting client's <see cref="LiteNetLib.NetPeer"/>).</summary>
        public readonly object EngagerKey;

        /// <summary>Id of the engaging player's party; interactions from that party stay allowed.</summary>
        public readonly string EngagerPartyId;

        public readonly string PartyId;

        /// <summary>Whether the engaging player's party was the defender when the encounter opened.</summary>
        public readonly bool EngagerIsDefender;

        /// <summary>Whether the party's AI was already disabled before the hold, so release preserves that state.</summary>
        public readonly bool WasAiDisabled;

        /// <summary>Whether the party had a scripted settlement route when the engagement began.</summary>
        public readonly bool PreserveSettlementRoute;

        /// <summary>Conversation request that currently owns this engagement.</summary>
        public readonly string RequestId;

        public Engagement(
            object engagerKey,
            string engagerPartyId,
            string partyId,
            bool engagerIsDefender,
            bool wasAiDisabled,
            string requestId,
            bool preserveSettlementRoute)
        {
            EngagerKey = engagerKey;
            EngagerPartyId = engagerPartyId;
            PartyId = partyId;
            EngagerIsDefender = engagerIsDefender;
            WasAiDisabled = wasAiDisabled;
            PreserveSettlementRoute = preserveSettlementRoute;
            RequestId = requestId;
        }
    }

    /// <summary>
    /// Begins or refreshes an engagement. A player cannot replace a live engagement with a different target, and a
    /// target another player already holds is refused. Refreshing keeps the AI state recorded when the engagement
    /// began, so releasing it restores what the party was doing before.
    /// </summary>
    public bool TryBeginEngagement(
        object engagerKey,
        string engagerPartyId,
        string partyId,
        bool wasAiDisabled,
        bool engagerIsDefender = false,
        string requestId = null,
        bool preserveSettlementRoute = false)
    {
        if (engagerKey == null || partyId == null) return false;

        lock (stateLock)
        {
            if (disposed) return false;
            if (engagements.TryGetValue(engagerKey, out var current))
            {
                if (current.PartyId != partyId) return false;

                engagements[engagerKey] = new Engagement(
                    engagerKey,
                    engagerPartyId,
                    partyId,
                    current.EngagerIsDefender || engagerIsDefender,
                    current.WasAiDisabled,
                    requestId,
                    current.PreserveSettlementRoute);
                return true;
            }

            // One player per target, see the class remarks.
            if (engagements.Values.Any(x => x.PartyId == partyId)) return false;

            engagements.Add(engagerKey, new Engagement(
                engagerKey,
                engagerPartyId,
                partyId,
                engagerIsDefender,
                wasAiDisabled,
                requestId,
                preserveSettlementRoute));
            isEmpty = false;
            return true;
        }
    }

    /// <summary>Gets the engagement owned by the given player, if any.</summary>
    public bool TryGetEngagement(object engagerKey, out Engagement engagement)
    {
        engagement = default;
        if (engagerKey == null) return false;

        lock (stateLock)
        {
            return engagements.TryGetValue(engagerKey, out engagement);
        }
    }

    /// <summary>Ends <paramref name="engagerKey"/>'s engagement, returning the engaged party for release.</summary>
    public bool TryEndEngagement(
        object engagerKey,
        out string partyId,
        out Engagement engagement,
        out bool shouldReleaseParty,
        string expectedRequestId = null,
        bool requireRequestIdMatch = false)
    {
        partyId = null;
        engagement = default;
        shouldReleaseParty = false;

        if (engagerKey == null) return false;

        lock (stateLock)
        {
            if (!engagements.TryGetValue(engagerKey, out engagement)) return false;
            if (requireRequestIdMatch && engagement.RequestId != expectedRequestId) return false;
            var endedPartyId = partyId = engagement.PartyId;
            engagements.Remove(engagerKey);
            shouldReleaseParty = !engagements.Values.Any(x => x.PartyId == endedPartyId);
            isEmpty = engagements.Count == 0;

            if (engagement.EngagerPartyId != null)
                loggedDeferralsByEngagerPartyId.Remove(engagement.EngagerPartyId);
            // Its holder let the party go, so a later deferral of it logs again for every player.
            foreach (var deferrals in loggedDeferralsByEngagerPartyId.Values)
                deferrals.Remove(endedPartyId);
            return true;
        }
    }

    public bool TryEndEngagement(object engagerKey, out string partyId, out Engagement engagement) =>
        TryEndEngagement(engagerKey, out partyId, out engagement, out _);

    /// <summary>Gets the engagement holding the given party, if any.</summary>
    public bool TryGetEngagement(string partyId, out Engagement engagement)
    {
        engagement = default;

        if (partyId == null) return false;

        lock (stateLock)
        {
            engagement = engagements.Values.FirstOrDefault(x => x.PartyId == partyId);
            return engagement.PartyId != null;
        }
    }

    /// <summary>Must run on the game thread: reads the party's live army attachment.</summary>
    public bool HoldsPartyOrItsArmy(object engagerKey, PartyBase engagerParty, PartyBase party)
    {
        var leader = party.MobileParty?.AttachedTo?.Party;
        string leaderPartyId = null;
        return ObjectManager.TryGetId(engagerParty, out var engagerPartyId) &&
               ObjectManager.TryGetId(party, out var partyId) &&
               (leader == null || ObjectManager.TryGetId(leader, out leaderPartyId)) &&
               HoldsPartyOrItsArmy(engagerKey, engagerPartyId, partyId, leaderPartyId);
    }

    /// <summary>
    /// Checks whether the engagement belongs to the given peer and engager party and holds the target.
    /// Vanilla's army menu talks to attached members while the hold stays on the leader, so the
    /// leader's hold also covers an attached member unless another player holds that member directly.
    /// </summary>
    public bool HoldsPartyOrItsArmy(object engagerKey, string engagerPartyId, string partyId, string leaderPartyId)
    {
        if (engagerKey == null || engagerPartyId == null || partyId == null) return false;

        lock (stateLock)
        {
            if (!engagements.TryGetValue(engagerKey, out var held) || held.EngagerPartyId != engagerPartyId) return false;
            if (held.PartyId == partyId) return true;
            if (leaderPartyId == null || held.PartyId != leaderPartyId) return false;

            return !engagements.Values.Any(engagement => engagement.PartyId == partyId);
        }
    }

    public bool IsEngagerParty(string partyId, string engagerPartyId)
    {
        if (partyId == null || engagerPartyId == null) return false;

        lock (stateLock)
        {
            return engagements.Values.Any(x => x.PartyId == partyId && x.EngagerPartyId == engagerPartyId);
        }
    }

    /// <summary>True when the party is engaged by a player other than <paramref name="engagerKey"/>.</summary>
    public bool IsEngagedByOther(string partyId, object engagerKey)
    {
        if (partyId == null) return false;

        lock (stateLock)
        {
            return engagements.Values.Any(x => x.PartyId == partyId) &&
                engagements.Values.All(x => x.PartyId != partyId || !ReferenceEquals(x.EngagerKey, engagerKey));
        }
    }

    /// <summary>
    /// Defers a server-detected encounter when the player or <paramref name="partyId"/> is already in another
    /// conversation. <paramref name="firstDeferral"/> is true only the first time until the conversation behind the
    /// deferral ends, so the caller logs each deferral once.
    /// </summary>
    public bool TryDefer(object engagerKey, string engagerPartyId, string partyId, out bool firstDeferral)
    {
        firstDeferral = false;

        if (engagerKey == null || engagerPartyId == null || partyId == null) return false;

        lock (stateLock)
        {
            if (disposed) return false;

            if (!IsInOtherConversation(engagerKey, engagerPartyId, partyId)) return false;

            if (!loggedDeferralsByEngagerPartyId.TryGetValue(engagerPartyId, out var deferrals))
            {
                deferrals = new HashSet<string>();
                loggedDeferralsByEngagerPartyId[engagerPartyId] = deferrals;
            }

            firstDeferral = deferrals.Add(partyId);
            return true;
        }
    }

    /// <summary>Marks two player parties as being in a conversation with each other; only they may interact until it ends.</summary>
    public void BeginPvpConversation(string partyIdA, string partyIdB)
    {
        if (partyIdA == null || partyIdB == null) return;

        lock (stateLock)
        {
            if (disposed) return;
            pvpPartnersByPartyId[partyIdA] = partyIdB;
            pvpPartnersByPartyId[partyIdB] = partyIdA;
            pvpIsEmpty = false;
        }
    }

    /// <summary>Ends the PvP conversation containing the given party, releasing both it and its partner.</summary>
    public void EndPvpConversation(string partyId)
    {
        if (partyId == null) return;

        lock (stateLock)
        {
            if (pvpPartnersByPartyId.TryGetValue(partyId, out var partnerId))
            {
                pvpPartnersByPartyId.Remove(partyId);
                pvpPartnersByPartyId.Remove(partnerId);
                RemovePvpPeer(partyId);
                RemovePvpPeer(partnerId);

                loggedDeferralsByEngagerPartyId.Remove(partyId);
                loggedDeferralsByEngagerPartyId.Remove(partnerId);
            }

            pvpIsEmpty = pvpPartnersByPartyId.Count == 0;
        }
    }

    /// <summary>Gets the conversation partner of a party in a PvP conversation, if any.</summary>
    public bool TryGetPvpPartner(string partyId, out string partnerId)
    {
        partnerId = null;
        if (partyId == null) return false;

        lock (stateLock)
        {
            return pvpPartnersByPartyId.TryGetValue(partyId, out partnerId);
        }
    }

    /// <summary>Marks a player party as talking to someone in its own party; nobody may interact with it until it ends.</summary>
    public void BeginOwnPartyConversation(string partyId)
    {
        if (partyId == null) return;

        lock (stateLock)
        {
            if (disposed) return;
            ownPartyConversationPartyIds.Add(partyId);
            ownPartyIsEmpty = false;
        }
    }

    /// <summary>Ends the given party's own-party conversation, if any.</summary>
    public void EndOwnPartyConversation(string partyId)
    {
        if (partyId == null) return;

        lock (stateLock)
        {
            if (ownPartyConversationPartyIds.Remove(partyId))
                loggedDeferralsByEngagerPartyId.Remove(partyId);

            ownPartyIsEmpty = ownPartyConversationPartyIds.Count == 0;
        }
    }

    /// <summary>True when the player party is talking to someone in its own party.</summary>
    public bool IsInOwnPartyConversation(string partyId)
    {
        if (partyId == null) return false;

        lock (stateLock)
        {
            return ownPartyConversationPartyIds.Contains(partyId);
        }
    }

    /// <summary>True when the player party is engaging an AI party, or is in a PvP or own-party conversation.</summary>
    public bool IsPartyInAnyConversation(string playerPartyId)
    {
        if (playerPartyId == null) return false;

        lock (stateLock)
        {
            return ownPartyConversationPartyIds.Contains(playerPartyId) ||
                pvpPartnersByPartyId.ContainsKey(playerPartyId) ||
                engagements.Values.Any(x => x.EngagerPartyId == playerPartyId);
        }
    }

    /// <summary>Records the peer of the (defender) client showing the popup for the given party.</summary>
    public void SetPvpDefenderPeer(string partyId, object peer)
    {
        if (partyId == null || peer == null) return;

        lock (stateLock)
        {
            if (disposed) return;
            pvpPeerByPartyId[partyId] = peer;
            pvpPartyIdByPeer[peer] = partyId;
        }
    }

    /// <summary>Maps a peer back to the PvP party it is the defender of, if any (for disconnect handling).</summary>
    public bool TryGetPvpPartyByPeer(object peer, out string partyId)
    {
        partyId = null;
        if (peer == null) return false;

        lock (stateLock)
        {
            return pvpPartyIdByPeer.TryGetValue(peer, out partyId);
        }
    }

    // True when the player engages another party, is in a PvP or own-party conversation, or another player holds the
    // party. Must be called under stateLock. A refresh by the same party still passes, the bandit barter relies on the
    // EngagerIsDefender merge.
    private bool IsInOtherConversation(object engagerKey, string engagerPartyId, string partyId)
    {
        if (ownPartyConversationPartyIds.Contains(engagerPartyId)) return true;

        if (engagements.TryGetValue(engagerKey, out var current))
            return current.PartyId != partyId;

        return pvpPartnersByPartyId.ContainsKey(engagerPartyId) ||
            engagements.Values.Any(x => x.PartyId == partyId);
    }

    // Drops the peer<->party mapping for a party leaving a PvP conversation. Must be called under stateLock.
    private void RemovePvpPeer(string partyId)
    {
        if (pvpPeerByPartyId.TryGetValue(partyId, out var peer))
        {
            pvpPeerByPartyId.Remove(partyId);
            pvpPartyIdByPeer.Remove(peer);
        }
    }

    private sealed class ReferenceObjectComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceObjectComparer Instance = new ReferenceObjectComparer();

        public new bool Equals(object x, object y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
