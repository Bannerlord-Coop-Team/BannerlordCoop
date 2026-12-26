using GameInterface.Configuration;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.Players;
using GameInterface.Services.Stances;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Who may fight a practice battle. It needs no war, so friends in one kingdom or clan can fight, and enemies
/// can't, because theirs is a real battle. Any number of players may join either side.</summary>
internal interface IPracticeBattleRules
{
    /// <summary>Why the two parties, together with the parties attached to them, can't start a practice battle now.</summary>
    PracticeBattleRefusal GetStartRefusal(PartyBase initiatorParty, PartyBase responderParty);

    /// <summary>Like <see cref="GetStartRefusal"/>, without what the battle factory checks itself when it creates the battle.</summary>
    PracticeBattleRefusal GetRefusalBeforeFactoryChecks(PartyBase initiatorParty, PartyBase responderParty);

    /// <summary>Why the party can't join this running practice battle.</summary>
    PracticeBattleRefusal GetJoinRefusal(MapEvent practiceBattle, PartyBase party);

    /// <summary>[Server] Whether the party may be added to the battle; true for every battle that isn't practice.</summary>
    bool MayBeAdded(MapEvent battle, PartyBase party);
}

/// <inheritdoc cref="IPracticeBattleRules"/>
internal sealed class PracticeBattleRules : IPracticeBattleRules
{
    private readonly ILiveModOptions modOptions;
    private readonly IPlayerManager playerManager;
    private readonly IFactionHostility factionHostility;
    private readonly IFieldBattleFactory battleFactory;
    private readonly IMapEventInitializationBarrier initializationBarrier;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;

    public PracticeBattleRules(
        ILiveModOptions modOptions,
        IPlayerManager playerManager,
        IFactionHostility factionHostility,
        IFieldBattleFactory battleFactory,
        IMapEventInitializationBarrier initializationBarrier,
        IPracticeBattleRegistry practiceBattleRegistry)
    {
        this.modOptions = modOptions;
        this.playerManager = playerManager;
        this.factionHostility = factionHostility;
        this.battleFactory = battleFactory;
        this.initializationBarrier = initializationBarrier;
        this.practiceBattleRegistry = practiceBattleRegistry;
    }

    public PracticeBattleRefusal GetStartRefusal(PartyBase initiatorParty, PartyBase responderParty)
    {
        var refusal = GetRefusalBeforeFactoryChecks(initiatorParty, responderParty);
        if (refusal != PracticeBattleRefusal.None) return refusal;

        // Such as safe passage and attack protection, so an accepted battle can start.
        return battleFactory.CanCreate(initiatorParty, responderParty)
            ? PracticeBattleRefusal.None
            : PracticeBattleRefusal.Unavailable;
    }

    public PracticeBattleRefusal GetRefusalBeforeFactoryChecks(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (!modOptions.Current.PracticeBattlesEnabled) return PracticeBattleRefusal.HostOff;
        if (!CanLead(initiatorParty.MobileParty) || !CanLead(responderParty.MobileParty)) return PracticeBattleRefusal.Unavailable;
        if (AnyAtWar(WithAttachedParties(initiatorParty), WithAttachedParties(responderParty))) return PracticeBattleRefusal.AtWar;

        return PracticeBattleRefusal.None;
    }

    public PracticeBattleRefusal GetJoinRefusal(MapEvent practiceBattle, PartyBase party)
    {
        if (!modOptions.Current.PracticeBattlesEnabled) return PracticeBattleRefusal.HostOff;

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

    /// <summary>The party and the parties that come into its battles with it.</summary>
    internal static IEnumerable<PartyBase> WithAttachedParties(PartyBase leader)
        => leader.MobileParty.AttachedParties.Select(party => party.Party).Append(leader);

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

    private bool AnyAtWar(IEnumerable<PartyBase> parties, IEnumerable<PartyBase> others)
        => parties.Any(party => others.Any(other => factionHostility.AreHostile(party, other)));
}
