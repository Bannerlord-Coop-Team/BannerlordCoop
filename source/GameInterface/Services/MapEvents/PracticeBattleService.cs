using GameInterface.Configuration;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Villages.Interfaces;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Who may fight a practice battle, and its start. It needs no war, so friends in one kingdom or clan can fight,
/// and enemies can't, because theirs is a real battle. Any number of players may join either side.</summary>
internal interface IPracticeBattleService
{
    /// <summary>Why the two parties, together with the parties attached to them, can't start a practice battle now.</summary>
    PracticeBattleRefusal GetStartRefusal(PartyBase initiatorParty, PartyBase responderParty);

    /// <summary>[Server, game thread] Creates and marks the battle. Returns its id, or null when no battle is left behind.</summary>
    string Start(PartyBase initiatorParty, PartyBase responderParty);

    /// <summary>Why the party can't join this running practice battle.</summary>
    PracticeBattleRefusal GetJoinRefusal(MapEvent practiceBattle, PartyBase party);

    /// <summary>[Server] Whether the party may be added to the battle; true for every battle that isn't practice.</summary>
    bool MayBeAdded(MapEvent battle, PartyBase party);
}

/// <inheritdoc cref="IPracticeBattleService"/>
internal sealed class PracticeBattleService : IPracticeBattleService
{
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IMapEventInitializationBarrier initializationBarrier;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;
    private readonly IPracticeBattleHealth practiceBattleHealth;

    public PracticeBattleService(
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IMapEventInitializationBarrier initializationBarrier,
        IPracticeBattleRegistry practiceBattleRegistry,
        IPracticeBattleHealth practiceBattleHealth)
    {
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.initializationBarrier = initializationBarrier;
        this.practiceBattleRegistry = practiceBattleRegistry;
        this.practiceBattleHealth = practiceBattleHealth;
    }

    public PracticeBattleRefusal GetStartRefusal(PartyBase initiatorParty, PartyBase responderParty)
    {
        var refusal = GetPracticeRefusal(initiatorParty, responderParty);
        if (refusal != PracticeBattleRefusal.None) return refusal;

        // The factory's own refusals too, such as safe passage and attack protection, so an accepted battle can start.
        return MapEventBattleFactory.CanCreateMapEvent(initiatorParty, responderParty, default)
            ? PracticeBattleRefusal.None
            : PracticeBattleRefusal.Unavailable;
    }

    public string Start(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (GetPracticeRefusal(initiatorParty, responderParty) != PracticeBattleRefusal.None) return null;

        // A party can still hold the record of an earlier battle, because a broken link to an ended battle is cleared without
        // giving the health back. That record isn't this start's to drop.
        var partiesWithoutRecord = WithAttachedParties(initiatorParty).Concat(WithAttachedParties(responderParty))
            .Where(party => !practiceBattleHealth.HasRecord(party))
            .ToList();
        try
        {
            // Marked before its parties join, so its join refusals and the reinforcement check apply from its start.
            var battle = MapEventBattleFactory.CreateFieldBattle(initiatorParty, responderParty, default, practiceBattleRegistry.Mark);

            // A battle that failed to commit has no id and is already torn down. Finalizing it too would never return, because
            // its sides still list parties that are no longer in it.
            return battle != null && objectManager.TryGetIdWithLogging(battle, out var mapEventId) ? mapEventId : null;
        }
        finally
        {
            // A failed start lets its parties go without the normal removal, which would have ended their records.
            foreach (var party in partiesWithoutRecord.Where(party => party.MapEventSide == null))
                practiceBattleHealth.Forget(party);
        }
    }

    public PracticeBattleRefusal GetJoinRefusal(MapEvent practiceBattle, PartyBase party)
    {
        if (!ModConfigProvider.ModOptions.PracticeBattlesEnabled) return PracticeBattleRefusal.HostOff;

        var mobileParty = party?.MobileParty;
        if (!CanTakePart(mobileParty)) return PracticeBattleRefusal.Unavailable;

        // An AI party only comes along with its army leader.
        var comesWithItsLeader = mobileParty.AttachedTo?.MapEvent == practiceBattle;
        if (!playerManager.Contains(mobileParty) && !comesWithItsLeader) return PracticeBattleRefusal.Unavailable;

        if (AnyAtWar(new[] { party }, practiceBattle.InvolvedParties)) return PracticeBattleRefusal.AtWar;

        return PracticeBattleRefusal.None;
    }

    public bool MayBeAdded(MapEvent battle, PartyBase party)
    {
        if (!practiceBattleRegistry.IsPractice(battle)) return true;

        // Until this battle is committed only its start adds parties. That checked the war for everyone but the fitness only
        // of the two leaders, not of the players attached to them.
        if (initializationBarrier.IsPending(battle)) return !IsUnfitPlayer(party.MobileParty);

        return GetJoinRefusal(battle, party) == PracticeBattleRefusal.None;
    }

    // Everything but the factory's own refusals.
    private PracticeBattleRefusal GetPracticeRefusal(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (!ModConfigProvider.ModOptions.PracticeBattlesEnabled) return PracticeBattleRefusal.HostOff;
        if (!CanLead(initiatorParty.MobileParty) || !CanLead(responderParty.MobileParty)) return PracticeBattleRefusal.Unavailable;
        if (AnyAtWar(WithAttachedParties(initiatorParty), WithAttachedParties(responderParty))) return PracticeBattleRefusal.AtWar;

        return PracticeBattleRefusal.None;
    }

    // An attached party fights its army leader's battles, so it starts none.
    private bool CanLead(MobileParty party)
        => CanTakePart(party) && party.CurrentSettlement == null && party.AttachedTo == null;

    // Not at sea for now, because ship damage in a practice battle isn't covered. Not from a siege camp, because a besieger
    // gets a siege battle, whose Leave option the mod doesn't control.
    private bool CanTakePart(MobileParty party)
        => party != null && !party.IsCurrentlyAtSea && party.BesiegedSettlement == null && !IsUnfitPlayer(party);

    // The game drops a wounded player's party from a battle, and one whose hero is a prisoner has nobody to fight for it.
    private bool IsUnfitPlayer(MobileParty party)
        => playerManager.Contains(party) && (party.LeaderHero == null || party.LeaderHero.IsWounded);

    private static IEnumerable<PartyBase> WithAttachedParties(PartyBase leader)
        => leader.MobileParty.AttachedParties.Select(party => party.Party).Append(leader);

    private static bool AnyAtWar(IEnumerable<PartyBase> parties, IEnumerable<PartyBase> others)
        => parties.Any(party => others.Any(other => VillageHostileFactionStanceHelper.AreHostile(party, other)));
}
