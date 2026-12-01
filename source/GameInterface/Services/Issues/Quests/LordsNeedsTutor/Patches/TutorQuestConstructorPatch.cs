using Common;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

// The owner constructs a quest before acceptance is confirmed. Only the server removes the governor.
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), MethodType.Constructor, new[] { typeof(string), typeof(Hero), typeof(Hero) })]
internal class TutorQuestConstructorPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => TutorTranspilerHelpers.ReplaceSingleCall(instructions,
        AccessTools.Method(typeof(ChangeGovernorAction), nameof(ChangeGovernorAction.RemoveGovernorOf)),
        AccessTools.Method(typeof(TutorQuestConstructorPatch), nameof(RemoveGovernor)));

    private static void RemoveGovernor(Hero hero)
    {
        if (ModInformation.IsServer) ChangeGovernorAction.RemoveGovernorOf(hero);
    }
}
