using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>Only the owner's running quest needs conversation lines, markers and town characters.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TheSpyPartyOwnerPatches
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.SetDialogs))]
    private static bool SetDialogs() => ModInformation.IsClient;

    // The constructor tracks the town even on the unstarted server copy, which can be dismissed without FinalizeQuest.
    [HarmonyPrefix]
    [HarmonyPatch(typeof(QuestBase), nameof(QuestBase.AddTrackedObject))]
    private static bool TrackTown(QuestBase __instance) => __instance is not Quest || ModInformation.IsClient;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
    private static bool Accept(Quest __instance)
    {
        if (!ModInformation.IsClient || __instance.QuestGiver.Issue?.IssueQuest != __instance ||
            __instance.JournalEntries.Count != 0) return false;
        if (MobileParty.MainParty != null) return true;

        // A capture during the conversation leaves no main party for Settlement.CurrentSettlement.
        __instance.StartQuest();
        __instance.AddLog(__instance.QuestStartedLog);
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.IsLocationTrackedByQuest))]
    private static bool TrackCenter() => PlayerEncounter.LocationEncounter != null;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnSettlementLeft))]
    private static bool Leave(MobileParty party) => party != null;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMissionStarted))]
    private static bool PopulateCenter(Quest __instance)
    {
        if (!__instance.IsOngoing || MobileParty.MainParty == null ||
            Settlement.CurrentSettlement != __instance._selectedSettlement ||
            CampaignMission.Current?.Location?.StringId != "center") return false;

        // CurrentSettlement can sync before the local encounter and skip the settlement entry event.
        __instance._addSpyNpcsToSettlement = true;
        return true;
    }
}
