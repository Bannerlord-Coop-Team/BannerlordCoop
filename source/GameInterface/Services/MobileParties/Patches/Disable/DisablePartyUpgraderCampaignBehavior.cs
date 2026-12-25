using Common;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties.Extensions;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.MobileParties.Patches.Disable;

[HarmonyPatch(typeof(PartyUpgraderCampaignBehavior))]
internal class DisablePartyUpgraderCampaignBehavior
{
    [HarmonyPatch(nameof(PartyUpgraderCampaignBehavior.RegisterEvents))]
    static bool Prefix() => ModInformation.IsServer;
}

[HarmonyPatch(typeof(PartyUpgraderCampaignBehavior))]
internal class PartyUpgraderCampaignBehaviorPatches
{
    // This listener spends an AI lord's gold on upgrades after a battle, which a practice battle must not trigger.
    [HarmonyPatch(nameof(PartyUpgraderCampaignBehavior.MapEventEnded))]
    [HarmonyPrefix]
    private static bool MapEventEndedPrefix(MapEvent mapEvent) => !PracticeBattles.IsPracticeBattle(mapEvent);

    [HarmonyPatch(nameof(PartyUpgraderCampaignBehavior.UpgradeReadyTroops))]
    [HarmonyPrefix]
    public static bool UpgradeReadyTroopsPrefix(PartyUpgraderCampaignBehavior __instance, PartyBase party)
    {
        // Replace MainParty check
        if ((party.IsMobile && party.MobileParty.IsPlayerParty()) || !party.IsActive) return false;

        TroopRoster memberRoster = party.MemberRoster;
        PartyTroopUpgradeModel partyTroopUpgradeModel = Campaign.Current.Models.PartyTroopUpgradeModel;
        for (int i = 0; i < memberRoster.Count; i++)
        {
            TroopRosterElement elementCopyAtIndex = memberRoster.GetElementCopyAtIndex(i);
            if (!partyTroopUpgradeModel.IsTroopUpgradeable(party, elementCopyAtIndex.Character)) continue;

            List<PartyUpgraderCampaignBehavior.TroopUpgradeArgs> possibleUpgradeTargets = __instance.GetPossibleUpgradeTargets(party, elementCopyAtIndex);
            if (possibleUpgradeTargets.Count <= 0) continue;

            PartyUpgraderCampaignBehavior.TroopUpgradeArgs upgradeArgs = __instance.SelectPossibleUpgrade(possibleUpgradeTargets);
            __instance.UpgradeTroop(party, i, upgradeArgs);
        }

        return false;
    }
}