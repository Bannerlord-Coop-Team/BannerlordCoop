using Common;
using Common.Util;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Substitutes registered heroes only while the accepting client constructs its quest.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(HeroCreator), nameof(HeroCreator.CreateSpecialHero))]
internal static class QuestHeroCreationPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref Hero __result)
    {
        if (ModInformation.IsServer || !GameThread.Instance.IsGameThread || !AllowedThread.IsThisThreadAllowed() ||
            !ContainerProvider.TryResolve<IQuestSolutionAcceptCoordinator>(out var coordinator) ||
            !coordinator.TryTakeQuestHero(out var hero)) return true;

        __result = hero;
        return false;
    }
}
