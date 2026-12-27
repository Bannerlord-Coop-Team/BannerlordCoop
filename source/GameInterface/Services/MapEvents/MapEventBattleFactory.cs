using Common.Logging;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.Issues.Quests.ArmyOfPoachers;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Creates field battles between two parties.</summary>
internal interface IFieldBattleFactory
{
    /// <summary>Whether the two parties can get a field battle now.</summary>
    bool CanCreate(PartyBase attacker, PartyBase defender);

    /// <summary>Creates the battle, running <paramref name="beforeInitialize"/> on it before its parties join. Returns null when
    /// these parties would get no battle or another kind.</summary>
    MapEvent Create(PartyBase attacker, PartyBase defender, Action<MapEvent> beforeInitialize);
}

/// <summary>
/// Recreates the battle-type selection performed by
/// <c>TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.StartBattleInternal</c> so the server can create the
/// authoritative <see cref="MapEvent"/> on a client's behalf.
/// </summary>
/// <remarks>
/// The branch order here mirrors vanilla <c>StartBattleInternal</c> exactly. The "force" decisions come from the
/// requesting client (<see cref="BattleCreationFlags"/>); the settlement/siege/blockade decisions are derived from
/// the parties' own state, which is already synchronized on the server.
/// </remarks>
internal sealed class MapEventBattleFactory : IFieldBattleFactory
{
    private static readonly ILogger Logger = LogManager.GetLogger<MapEventBattleFactory>();

    /// <summary>
    /// Creates the <see cref="MapEvent"/> the supplied parties would produce in <c>StartBattleInternal</c>.
    /// Must be called on the main thread with synchronization patches enabled.
    /// </summary>
    /// <returns>The created <see cref="MapEvent"/>, or null if no proper type could be determined.</returns>
    public static MapEvent CreateMapEvent(PartyBase attacker, PartyBase defender, BattleCreationFlags flags)
    {
        if (!CanCreateMapEvent(attacker, defender, flags))
        {
            Logger.Warning(
                "Rejecting map event creation for unavailable parties. Attacker={Attacker}, Defender={Defender}",
                attacker?.MobileParty?.StringId ?? attacker?.Settlement?.StringId,
                defender?.MobileParty?.StringId ?? defender?.Settlement?.StringId);
            return null;
        }

        var mapEventManager = Campaign.Current.MapEventManager;

        if (TryCreateForcedMapEvent(attacker, defender, flags, out var mapEvent))
            return mapEvent;

        if (defender.IsSettlement)
            return CreateSettlementMapEvent(attacker, defender, flags);

        if (TryCreateAmbushOrBlockadeMapEvent(attacker, defender, flags, out mapEvent))
            return mapEvent;

        if (TryCreateMobileSettlementMapEvent(attacker, defender, out mapEvent))
            return mapEvent;

        return CreateFieldBattleEvent(attacker, defender, mapEventManager);
    }

    // Without flags, because nothing forces another kind of battle here.
    public bool CanCreate(PartyBase attacker, PartyBase defender)
        => CanCreateMapEvent(attacker, defender, flags: default) && WillCreateFieldBattle(attacker, defender, flags: default);

    public MapEvent Create(PartyBase attacker, PartyBase defender, Action<MapEvent> beforeInitialize)
    {
        if (!CanCreate(attacker, defender)) return null;

        return CreateFieldBattleEvent(attacker, defender, Campaign.Current.MapEventManager, beforeInitialize);
    }

    internal static bool CanCreateMapEvent(PartyBase attacker, PartyBase defender, BattleCreationFlags flags)
    {
        if (attacker == null || defender == null || ReferenceEquals(attacker, defender) ||
            attacker.MapEventSide != null || defender.MapEventSide != null) return false;

        if (DefaultMobilePartyAIModelPatches.IsAttackPrevented(
                attacker.MobileParty,
                defender.MobileParty))
            return false;

        if (!WillCreateFieldBattle(attacker, defender, flags)) return true;
        var attackerMobileParty = attacker.MobileParty;
        var defenderMobileParty = defender.MobileParty;
        if (attackerMobileParty?.IsActive != true || defenderMobileParty?.IsActive != true) return false;
        if (attackerMobileParty.CurrentSettlement == null && defenderMobileParty.CurrentSettlement == null) return true;

        // This quest fights inside its village, with the owner's party still in the settlement.
        return ContainerProvider.TryResolve<PoachersEncounterHandler>(out var poachers) &&
            poachers.IsVillageBattle(attackerMobileParty, defenderMobileParty);
    }

    // Whether an unforced request reaches the land sally-out branch of TryCreateMobileSettlementMapEvent. Port attackers get a blockade battle.
    internal static bool WillCreateUnforcedSallyOut(PartyBase attacker, PartyBase defender, BattleCreationFlags flags)
    {
        return !flags.IsForced && !defender.IsSettlement && IsInBesiegedSettlement(attacker) &&
            !attacker.MobileParty.IsTargetingPort;
    }

    private static bool WillCreateFieldBattle(PartyBase attacker, PartyBase defender, BattleCreationFlags flags)
    {
        if (flags.ForceRaid || flags.ForceSallyOut || flags.ForceVolunteers || flags.ForceSupplies)
            return false;

        if (defender.IsSettlement)
            return false;

        if (flags.IsSallyOutAmbush || flags.ForceBlockadeAttack || flags.ForceBlockadeSallyOutAttack)
            return false;

        if (IsInBesiegedSettlement(attacker))
            return false;

        return !defender.IsMobile || defender.MobileParty.BesiegedSettlement == null;
    }

    private static bool TryCreateForcedMapEvent(
        PartyBase attacker,
        PartyBase defender,
        BattleCreationFlags flags,
        out MapEvent mapEvent)
    {
        mapEvent = null;
        if (flags.ForceRaid)
        {
            mapEvent = RaidEventComponent.CreateRaidEvent(attacker, defender).MapEvent;
            return true;
        }

        if (flags.ForceSallyOut)
        {
            mapEvent = SiegeSallyOutEventComponent.CreateSiegeSallyOutEvent(attacker, defender).MapEvent;
            return true;
        }

        if (flags.ForceVolunteers)
        {
            mapEvent = ForceVolunteersEventComponent.CreateForceSuppliesEvent(attacker, defender).MapEvent;
            return true;
        }

        if (flags.ForceSupplies)
        {
            mapEvent = ForceSuppliesEventComponent.CreateForceSuppliesEvent(attacker, defender).MapEvent;
            return true;
        }

        return false;
    }

    private static MapEvent CreateSettlementMapEvent(
        PartyBase attacker,
        PartyBase defender,
        BattleCreationFlags flags)
    {
        if (defender.Settlement.IsFortification)
            return SiegeAssaultEventComponent.CreateSiegeAssaultMapEvent(attacker, defender).MapEvent;

        if (defender.Settlement.IsVillage)
            return RaidEventComponent.CreateRaidEvent(attacker, defender).MapEvent;

        if (defender.Settlement.IsHideout)
            return HideoutEventComponent.CreateHideoutEvent(attacker, defender, flags.ForceHideoutSendTroops).MapEvent;

        Logger.Error(
            "Proper map event type could not be determined for settlement battle. Attacker={Attacker}, Defender={Defender}",
            attacker.Name,
            defender.Name);
        return null;
    }

    private static bool TryCreateAmbushOrBlockadeMapEvent(
        PartyBase attacker,
        PartyBase defender,
        BattleCreationFlags flags,
        out MapEvent mapEvent)
    {
        mapEvent = null;
        if (flags.IsSallyOutAmbush)
        {
            mapEvent = SiegeAmbushEventComponent.CreateSiegeAmbushEvent(attacker, defender).MapEvent;
            return true;
        }

        if (flags.ForceBlockadeAttack)
        {
            mapEvent = BlockadeBattleEventComponent.CreateBlockadeBattleMapEvent(attacker, defender, false).MapEvent;
            return true;
        }

        if (flags.ForceBlockadeSallyOutAttack)
        {
            mapEvent = BlockadeBattleEventComponent.CreateBlockadeBattleMapEvent(attacker, defender, true).MapEvent;
            return true;
        }

        return false;
    }

    private static bool IsInBesiegedSettlement(PartyBase party)
    {
        return party.IsMobile && party.MobileParty.CurrentSettlement?.SiegeEvent != null;
    }

    private static bool TryCreateMobileSettlementMapEvent(
        PartyBase attacker,
        PartyBase defender,
        out MapEvent mapEvent)
    {
        mapEvent = null;
        if (IsInBesiegedSettlement(attacker))
        {
            if (attacker.MobileParty.IsTargetingPort)
                mapEvent = BlockadeBattleEventComponent.CreateBlockadeBattleMapEvent(attacker, defender, true).MapEvent;
            else
                mapEvent = SiegeSallyOutEventComponent.CreateSiegeSallyOutEvent(attacker, defender).MapEvent;

            return true;
        }

        if (defender.IsMobile && defender.MobileParty.BesiegedSettlement != null)
        {
            mapEvent = SiegeOutsideEventComponent.CreateSiegeOutsideMapEvent(attacker, defender).MapEvent;
            return true;
        }

        return false;
    }

    private static MapEvent CreateFieldBattleEvent(
        PartyBase attacker, PartyBase defender, MapEventManager mapEventManager, Action<MapEvent> beforeInitialize = null)
    {
        var mapEvent = new MapEvent();
        beforeInitialize?.Invoke(mapEvent);
        mapEvent.Initialize(
            attacker,
            defender,
            new FieldBattleEventComponent(mapEvent));

        if (!mapEventManager.MapEvents.Contains(mapEvent))
            mapEventManager.OnMapEventCreated(mapEvent);

        return mapEvent;
    }
}
