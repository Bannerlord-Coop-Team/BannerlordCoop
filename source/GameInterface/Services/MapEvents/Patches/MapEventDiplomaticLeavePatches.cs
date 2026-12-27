using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using HarmonyLib;
using System.Collections.Generic;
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
        if (!ContainerProvider.TryResolve<IPlayerManager>(out var playerManager) ||
            !ContainerProvider.TryResolve<IObjectManager>(out var objectManager)) return true;

        // RemovePartyInternal only announces AI removals, so remember the players before the check.
        foreach (var player in playerManager.Players)
        {
            if (!objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var mobileParty) ||
                mobileParty.MapEvent == null)
                continue;

            __state ??= new();
            __state.Add((mobileParty.MapEvent, mobileParty.Party));
        }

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
