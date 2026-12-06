using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Villages.Patches;

[HarmonyPatch]
internal class VillageRaidEndPatch
{
    [HarmonyPatch(typeof(VillageHostileActionCampaignBehavior), nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixwait_menu_end_raiding_on_consequence()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        EndRaid();
        return false;
    }

    [HarmonyPatch(typeof(VillageHostileActionCampaignBehavior), nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_leaving_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixwait_menu_end_raiding_at_army_by_leaving_on_consequence()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        var party = MobileParty.MainParty;
        var army = party.Army;

        EndRaid();
        MessageBroker.Instance.Publish(party, new MobilePartyInArmyRemoved(army, party, party));
        return false;
    }

    [HarmonyPatch(typeof(VillageHostileActionCampaignBehavior), nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_abandoning_on_consequence))]
    [HarmonyPrefix]
    private static bool Prefixwait_menu_end_raiding_at_army_by_abandoning_on_consequence()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        var party = MobileParty.MainParty;
        var army = party.Army;

        EndRaid();
        MessageBroker.Instance.Publish(party, new AbandonArmy(army, party, party));
        return false;
    }

    private static void EndRaid()
    {
        var mapEvent = PlayerEncounter.Battle ?? MapEvent.PlayerMapEvent;
        if (mapEvent != null)
            MessageBroker.Instance.Publish(mapEvent, new MapEventFinalizeAttempted(mapEvent));
        else
            CloseLocalRaidMenu();
    }

    private static void CloseLocalRaidMenu()
    {
        if (PlayerEncounter.Current != null)
            PlayerEncounter.Finish(true);

        GameMenu.ExitToLast();
    }
}