using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>
/// Returns the <see cref="IAlternativeSolutionHeroOverride"/> companion from the vanilla
/// alternative solution hero getter while an override is active for that issue.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.AlternativeSolutionHero), MethodType.Getter)]
internal class AlternativeSolutionHeroOverridePatch
{
    [HarmonyPrefix]
    private static bool Prefix(IssueBase __instance, ref Hero __result)
    {
        if (!ContainerProvider.TryResolve<IAlternativeSolutionHeroOverride>(out var heroOverride))
        {
            return true;
        }

        if (!heroOverride.TryGet(__instance, out var hero))
        {
            return true;
        }

        __result = hero;
        return false;
    }
}
