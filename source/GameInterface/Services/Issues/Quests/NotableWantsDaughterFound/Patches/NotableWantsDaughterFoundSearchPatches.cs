using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>An inquiry may remain on screen while a cancellation or a change of settlement arrives.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundSearchPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.SearchTheVillage));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.TalkWithDaughterAfterRaid));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnBeforeMissionOpened));
    }

    private static bool Prefix(Quest __instance) => __instance.IsOngoing &&
        MobileParty.MainParty != null && Settlement.CurrentSettlement == __instance._targetVillage.Settlement;
}
