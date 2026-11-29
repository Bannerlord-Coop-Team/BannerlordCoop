using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using Common;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

// The server mirror is never started and other players have no quest, so vanilla's quest restrictions miss the pupil there
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TutorPupilRestrictionsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(QuestManager), nameof(QuestManager.CanHaveCampaignIssues));
        yield return AccessTools.Method(typeof(QuestManager), nameof(QuestManager.CanHeroEquipmentBeChanged));
        yield return AccessTools.Method(typeof(QuestManager), nameof(QuestManager.CanHeroLeadParty));
        yield return AccessTools.Method(typeof(QuestManager), nameof(QuestManager.CanHeroMarry));
        yield return AccessTools.Method(typeof(QuestManager), nameof(QuestManager.CanBeGovernorOrHavePartyRole));
    }

    private static void Postfix(Hero hero, ref bool result)
    {
        if (result && ContainerProvider.TryResolve<ILordsNeedsTutorService>(out var tutor) && tutor.IsTrainingPupil(hero)) result = false;
    }
}
