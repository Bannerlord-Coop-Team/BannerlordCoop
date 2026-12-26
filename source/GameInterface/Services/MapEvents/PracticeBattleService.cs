using GameInterface.Configuration;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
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
    private readonly IPracticeBattleRegistry practiceBattles;

    public PracticeBattleService(IObjectManager objectManager, IPracticeBattleRegistry practiceBattles)
    {
        this.objectManager = objectManager;
        this.practiceBattles = practiceBattles;
    }

    public PracticeBattleRefusal GetStartRefusal(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (!ModConfigProvider.ModOptions.PracticeBattlesEnabled) return PracticeBattleRefusal.HostOff;
        if (!CanLead(initiatorParty.MobileParty) || !CanLead(responderParty.MobileParty)) return PracticeBattleRefusal.Unavailable;
        if (AnyAtWar(WithAttachedParties(initiatorParty), WithAttachedParties(responderParty))) return PracticeBattleRefusal.AtWar;

        // The factory's own refusals too, such as safe passage and attack protection, so an accepted battle can start.
        return MapEventBattleFactory.CanCreateMapEvent(initiatorParty, responderParty, default)
            ? PracticeBattleRefusal.None
            : PracticeBattleRefusal.Unavailable;
    }

    public string Start(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (GetStartRefusal(initiatorParty, responderParty) != PracticeBattleRefusal.None) return null;

        // Marked before its parties join, so its join refusals and the reinforcement check apply from its start.
        var battle = MapEventBattleFactory.CreateFieldBattle(initiatorParty, responderParty, default, practiceBattles.Mark);

        // A battle that failed to commit has no id and is already torn down. Finalizing it too would never return, because
        // its sides still list parties that are no longer in it.
        return battle != null && objectManager.TryGetIdWithLogging(battle, out var mapEventId) ? mapEventId : null;
    }

    public PracticeBattleRefusal GetJoinRefusal(MapEvent practiceBattle, PartyBase party)
    {
        if (!ModConfigProvider.ModOptions.PracticeBattlesEnabled) return PracticeBattleRefusal.HostOff;

        var mobileParty = party?.MobileParty;
        // An AI party only comes along with its army leader.
        if (!CanTakePart(mobileParty) || (!mobileParty.IsPlayerParty() && mobileParty.AttachedTo?.MapEvent != practiceBattle))
            return PracticeBattleRefusal.Unavailable;

        return AnyAtWar(new[] { party }, practiceBattle.InvolvedParties) ? PracticeBattleRefusal.AtWar : PracticeBattleRefusal.None;
    }

    public bool MayBeAdded(MapEvent battle, PartyBase party)
    {
        if (!practiceBattles.IsPractice(battle)) return true;

        // The start already checked the two players and their armies, all but an unfit player in one of the armies.
        return InteractionPatches.IsInitializingBattle(battle)
            ? !IsUnfitPlayer(party.MobileParty)
            : GetJoinRefusal(battle, party) == PracticeBattleRefusal.None;
    }

    // An attached party fights its army leader's battles, so it starts none.
    private static bool CanLead(MobileParty party)
        => CanTakePart(party) && party.CurrentSettlement == null && party.AttachedTo == null;

    // Not at sea for now, because ship damage in a practice battle isn't covered. Not from a siege camp, because a besieger
    // gets a siege battle, and Leave isn't ours for it.
    private static bool CanTakePart(MobileParty party)
        => party != null && !party.IsCurrentlyAtSea && party.BesiegedSettlement == null && !IsUnfitPlayer(party);

    // The game drops a wounded player's party from a battle, and one whose hero is a prisoner has nobody to fight for it.
    private static bool IsUnfitPlayer(MobileParty party) => party.IsPlayerParty() && party.LeaderHero?.IsWounded != false;

    private static IEnumerable<PartyBase> WithAttachedParties(PartyBase leader)
        => leader.MobileParty.AttachedParties.Select(party => party.Party).Append(leader);

    private static bool AnyAtWar(IEnumerable<PartyBase> parties, IEnumerable<PartyBase> others)
        => parties.Any(party => others.Any(other => PlayerPartyHostileEncounterService.AreHostile(party, other)));
}
