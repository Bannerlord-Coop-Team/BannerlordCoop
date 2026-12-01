using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorAcceptPatches
{
    [HarmonyPatch(nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPrefix]
    private static bool AcceptPrefix(Quest __instance)
    {
        // Vanilla writes the start log after enrolling the pupil. A repeat must not enroll them or grant focus again.
        if (__instance._startQuestLog != null) return false;
        if (ModInformation.IsServer) return true;
        // The server adds the pupil to the clan and party and grants the focus, so the owner only starts the quest and its log
        __instance.StartQuest();
        __instance._youngHeroBeginningSkillPoints = __instance._youngHero.HeroDeveloper.GetTotalSkillPoints();
        __instance._targetSkillGain = __instance._youngHeroBeginningSkillPoints + Quest.TargetSkillPointDelta;
        var task = new TextObject("{=8GbGTDtL}{YOUNG_HERO.LINK}'s experience progress");
        Helpers.StringHelpers.SetCharacterProperties("YOUNG_HERO", __instance._youngHero.CharacterObject, task);
        __instance._startQuestLog = __instance.AddDiscreteLog(__instance.PlayerStartsQuestLogText, task, 0, Quest.TargetSkillPointDelta);
        __instance._checkForMissionEnd = true;
        foreach (var skill in Skills.All) __instance._oldSkillValues[skill] = __instance._youngHero.GetSkillValue(skill);
        return false;
    }
}

// Only the owner's client starts the quest and registers its listeners. The server drives the mirror through relays.
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(QuestBase), nameof(QuestBase.StartQuest))]
internal class TutorMirrorStartPatch
{
    private static bool Prefix(QuestBase __instance) => __instance is not Quest || ModInformation.IsClient;
}
