using Common;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorSuccessPatches
{
    [HarmonyPatch(nameof(Quest.QuestCompletedWithSuccessAfterConversation))]
    [HarmonyPrefix]
    private static bool SuccessBranchPrefix(Quest __instance)
    {
        // The server's finalization proof checks the training before calling the consequence.
        return !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
            dispatcher.BeforeQuestBranch(__instance, (byte)LordsNeedsTutorBranch.Success);
    }

    // Move vanilla's success line ahead of FinalizeQuest so the owner receives it in the ending journal.
    [HarmonyPatch(nameof(Quest.OnCompleteWithSuccess))]
    [HarmonyPrefix]
    private static void SuccessLogPrefix(Quest __instance)
    {
        if (ModInformation.IsServer) __instance.AddLog(__instance.SuccessQuestLogText);
    }

    [HarmonyPatch(nameof(Quest.QuestCompletedWithSuccessAfterConversation))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> SuccessTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = ReplaceSingleCall(instructions,
            AccessTools.Method(typeof(QuestBase), nameof(QuestBase.AddLog)),
            AccessTools.Method(typeof(TutorSuccessPatches), nameof(AddLateSuccessLog)));
        // The server pays the reward and sends the gift pop-up to the owner.
        return ReplaceSingleCall(code,
            AccessTools.Method(typeof(MBInformationManager), nameof(MBInformationManager.AddQuickInformation)),
            AccessTools.Method(typeof(TutorSuccessPatches), nameof(NotifyReward)));
    }

    private static JournalLog AddLateSuccessLog(QuestBase quest, TextObject text, bool hideInformation)
    {
        // SuccessLogPrefix already wrote the server's line before the ending journal was sent.
        if (ModInformation.IsServer) return null;
        return quest.AddLog(text, hideInformation);
    }

    private static void NotifyReward(TextObject message, int priority, BasicCharacterObject character, Equipment equipment, string sound)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<ILordsNeedsTutorProgress>(out var progress)) progress.NotifyReward(message);
    }

    private static IEnumerable<CodeInstruction> ReplaceSingleCall(
        IEnumerable<CodeInstruction> instructions, MethodInfo original, MethodInfo replacement)
    {
        var code = instructions.ToList();
        var count = code.Count(instruction => instruction.Calls(original));
        if (count != 1) throw new InvalidOperationException($"Expected one Tutor call to {original.Name}, found {count}.");
        return code.MethodReplacer(original, replacement);
    }
}
