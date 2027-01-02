using Common;
using Common.Messaging;
using GameInterface.Services.PartyBases.Extensions;
using GameInterface.Services.SiegeEvents.Messages;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Siege;

namespace GameInterface.Services.SiegeEvents.Patches;

/// <summary>
/// Only the server decides which parties a diplomatic change pulls out of a siege, and those leaves replicate.
/// Clients re-fire this check when they apply a kingdom, stance or owner change, and a client copy that differs
/// would lift sieges the server keeps. The server announces which parties the check pulled out so their
/// clients can show the "no longer enemies" menu.
/// </summary>
[HarmonyPatch(typeof(PartyDiplomaticHandlerCampaignBehavior), nameof(PartyDiplomaticHandlerCampaignBehavior.CheckSiegeEventContinuity))]
internal class SiegeDiplomaticLeavePatches
{
    private sealed class PlayerSiegeParties
    {
        public MobileParty[] Besiegers { get; }
        public MobileParty[] Defenders { get; }

        public PlayerSiegeParties(MobileParty[] besiegers, MobileParty[] defenders)
        {
            Besiegers = besiegers;
            Defenders = defenders;
        }
    }

    [HarmonyPrefix]
    private static bool Prefix(SiegeEvent siegeEvent, out PlayerSiegeParties __state)
    {
        __state = null;
        if (ModInformation.IsClient) return false;

        // Player parties on each side before vanilla removes anyone. The postfix keeps the ones it pulled out.
        var besiegers = siegeEvent.BesiegerCamp.GetInvolvedPartiesForEventType(siegeEvent.GetCurrentBattleType())
            .Where(party => party.IsPlayerParty())
            .Select(party => party.MobileParty)
            .ToArray();
        var defenders = siegeEvent.BesiegedSettlement.Parties
            .Where(defender => defender.Party.IsPlayerParty())
            .ToArray();

        __state = new PlayerSiegeParties(besiegers, defenders);
        return true;
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var getPlayerSiegeEvent = AccessTools.PropertyGetter(typeof(PlayerSiege), nameof(PlayerSiege.PlayerSiegeEvent));
        var matches = codes.Where(code => code.Calls(getPlayerSiegeEvent)).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one PlayerSiege.PlayerSiegeEvent read in CheckSiegeEventContinuity, found {matches.Length}");

        // Skip vanilla's local-player siege branch on the server even when a peace barter sets MainParty.
        matches[0].opcode = OpCodes.Ldnull;
        matches[0].operand = null;
        return codes;
    }

    [HarmonyPostfix]
    private static void Postfix(SiegeEvent siegeEvent, PlayerSiegeParties __state)
    {
        if (__state == null) return;

        var settlement = siegeEvent.BesiegedSettlement;
        foreach (var party in __state.Besiegers)
        {
            if (party.BesiegerCamp == siegeEvent.BesiegerCamp) continue;

            MessageBroker.Instance.Publish(party, new PartyLeftSiegeByDiplomacy(party, settlement.MapFaction));
        }

        foreach (var party in __state.Defenders)
        {
            // Vanilla only evicts settlement parties while besiegers remain, and names the camp leader's faction.
            if (party.CurrentSettlement == settlement) continue;

            MessageBroker.Instance.Publish(party,
                new PartyLeftSiegeByDiplomacy(party, siegeEvent.BesiegerCamp.LeaderParty.MapFaction));
        }
    }
}
