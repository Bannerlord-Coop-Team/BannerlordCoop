using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>
/// Returns the <see cref="AlternativeSolutionHeroOverride"/> companion from the vanilla
/// alternative solution hero getter while an override is active.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.AlternativeSolutionHero), MethodType.Getter)]
internal class AlternativeSolutionHeroOverridePatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref Hero __result)
    {
        if (!AlternativeSolutionHeroOverride.TryGet(out var hero))
        {
            return true;
        }

        __result = hero;
        return false;
    }
}
