using HarmonyLib;
using TaleWorlds.MountAndBlade;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Patches;

/// <summary>Holds the thug's after tournament talk until the tournament mission is gone.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class BettingFraudEndConversationPatches
{
    // Co-op switches menus while the tournament mission is up, and the thug's map talk cant open over a mission
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnGameMenuOpened))]
    [HarmonyPrefix]
    private static bool GameMenuOpenedPrefix()
    {
        return Mission.Current == null;
    }
}
