using Common.Logging;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Villages.Interfaces;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Handlers;

internal static class MapEventHostileActionConsequences
{
    private static readonly ILogger Logger = LogManager.GetLogger(typeof(MapEventHostileActionConsequences));

    // The -10 player-hostility relation penalty vanilla applies against the target faction leader
    // when an attack first turns a faction hostile (the war block of BeHostileAction).
    private const int PlayerHostilityRelationPenalty = -10;

    internal static void Apply(MapEvent mapEvent, PartyBase attackerParty, string source)
    {
        try
        {
            if (Campaign.Current == null)
                return;

            if (attackerParty == null)
            {
                Logger.Warning("Could not resolve attacker party for {Source} hostile-action consequences", source);
                return;
            }

            // OpponentSide is only meaningful while the attacker is a side in this event.
            if (attackerParty.MapEvent != mapEvent)
                return;

            var defenderParty = mapEvent.GetLeaderParty(attackerParty.OpponentSide);
            if (defenderParty == null)
                return;

            var attackerFaction = GetMapFaction(attackerParty.MapFaction);
            var defenderFaction = GetMapFaction(defenderParty.MapFaction);
            if (attackerFaction == null || defenderFaction == null || attackerFaction == defenderFaction)
                return;

            // Rejoining or simulating the same battle must not start the war again.
            if (ContainerProvider.TryResolve<IBattlePeaceTracker>(out var peace) &&
                peace.MadePeace(mapEvent, attackerFaction, defenderFaction))
                return;

            if (Campaign.Current.Models.EncounterModel.IsEncounterExemptFromHostileActions(attackerParty, defenderParty))
                return;

            // Already hostile: nothing to declare, and this is what makes the consequence idempotent
            // across duplicate attack/join requests a client can send during the server round-trip.
            if (VillageHostileFactionStanceHelper.HasWarStance(attackerFaction, defenderFaction))
                return;

            if (attackerParty.LeaderHero != null && defenderFaction.Leader != null)
            {
                ChangeRelationAction.ApplyRelationChangeBetweenHeroes(attackerParty.LeaderHero, defenderFaction.Leader, PlayerHostilityRelationPenalty);
            }

            Logger.Debug("Applying {Source} hostile-action war between {AttackerFaction} and {DefenderFaction}", source, attackerFaction.Name, defenderFaction.Name);
            DeclareWarByPlayerHostility(attackerParty, attackerFaction, defenderFaction);
            VillageHostileFactionStanceHelper.ApplyWarStance(attackerFaction, defenderFaction);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to apply {Source} hostile-action consequences", source);
        }
    }

    private static void DeclareWarByPlayerHostility(PartyBase attackerParty, IFaction attackerFaction, IFaction defenderFaction)
    {
        using (new MainHeroSubstitutionScope(attackerParty.LeaderHero, attackerParty.MobileParty))
        {
            DeclareWarAction.ApplyByPlayerHostility(attackerFaction, defenderFaction);
        }
    }

    private static IFaction GetMapFaction(IFaction faction)
    {
        return faction?.MapFaction ?? faction;
    }
}