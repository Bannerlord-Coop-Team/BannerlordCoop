using GameInterface.Utils;
using HarmonyLib;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade.GauntletUI;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers.Patches;

/// <summary>
/// Closes the popup about the borrowed troops when its quest is gone without an answer, by a war or a lost connection for example.
/// </summary>
[HarmonyPatch(typeof(GauntletQueryManager), nameof(GauntletQueryManager.OnLateTick))]
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
internal class LandlordTrainingForRetainersPopupCleanupPatch
{
    private static void Prefix(object ____activeQueryData, ref Queue<Tuple<Type, object, bool, bool>> ____inquiryQueue) =>
        InquiryCleanup.Close(____activeQueryData, ref ____inquiryQueue, IsOfGoneQuest);

    // A lost connection drops the campaign without ending its quests, and an answer would then throw on the main menu
    private static bool IsOfGoneQuest(object data) =>
        data is InquiryData inquiry && inquiry.AffirmativeAction?.Target is Quest quest &&
        Campaign.Current?.QuestManager.Quests.Contains(quest) != true;
}
