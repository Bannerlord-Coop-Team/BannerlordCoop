using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Issue-only endings detach the quest before its own finalizer can run.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
internal class QuestHeroDismissalPatch
{
    [HarmonyPrefix]
    private static void Prefix(IssueBase __instance)
    {
        if (ModInformation.IsServer && __instance.IssueQuest?.IsOngoing == true &&
            ContainerProvider.TryResolve<IQuestHeroCleanup>(out var cleanup))
            cleanup.Dismiss(__instance);
    }
}
