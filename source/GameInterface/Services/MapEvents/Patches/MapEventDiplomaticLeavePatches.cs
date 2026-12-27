using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.PartyBases.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Only the server checks which parties leave a battle after a diplomatic change.
/// Repeating the check on clients can close the local encounter while the battle continues.
/// </summary>
[HarmonyPatch(typeof(PartyDiplomaticHandlerCampaignBehavior), nameof(PartyDiplomaticHandlerCampaignBehavior.CheckMapEvents))]
internal class MapEventDiplomaticLeavePatches
{
    [HarmonyPrefix]
    private static bool Prefix(out List<(MapEvent Battle, PartyBase Party)> __state)
    {
        __state = null;
        if (ModInformation.IsClient) return false;

        // RemovePartyInternal only announces AI removals, so remember the players before the check.
        __state = Campaign.Current.MapEventManager.MapEvents
            .SelectMany(battle => battle.InvolvedParties.Where(party => party.IsPlayerParty()),
                (battle, party) => (battle, party))
            .ToList();

        return true;
    }

    [HarmonyPostfix]
    private static void Postfix(List<(MapEvent Battle, PartyBase Party)> __state)
    {
        if (__state == null) return;

        foreach (var (battle, party) in __state)
        {
            if (!battle.IsFinalized && party.MapEvent == null)
                MessageBroker.Instance.Publish(party, new PartyLeftBattleByDiplomacy(battle, party));
        }
    }
}
