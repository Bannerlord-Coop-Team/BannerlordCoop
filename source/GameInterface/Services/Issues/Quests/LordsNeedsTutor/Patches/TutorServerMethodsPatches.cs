using Common;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorServerMethodsPatches
{
    [HarmonyPatch(nameof(Quest.QuestCompletedWithSuccessAfterConversation))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> SuccessTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        // SuccessLogPrefix writes the line before finalization, so skip vanilla's later copy on the server.
        var code = ReplaceSingleCall(instructions,
            AccessTools.Method(typeof(QuestBase), nameof(QuestBase.AddLog)),
            AccessTools.Method(typeof(TutorServerMethodsPatches), nameof(AddLateSuccessLog)));
        // The server pays the reward and sends the gift pop-up to the owner.
        return ReplaceSingleCall(code,
            AccessTools.Method(typeof(MBInformationManager), nameof(MBInformationManager.AddQuickInformation)),
            AccessTools.Method(typeof(TutorServerMethodsPatches), nameof(NotifyReward)));
    }

    private static JournalLog AddLateSuccessLog(QuestBase quest, TextObject text, bool hideInformation) =>
        ModInformation.IsServer ? null : quest.AddLog(text, hideInformation);

    private static void NotifyReward(TextObject message, int priority, BasicCharacterObject character, Equipment equipment, string sound)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<ILordsNeedsTutorProgress>(out var progress)) progress.NotifyReward(message);
    }

    // Only the server removes the pupil as governor and syncs that change.
    [HarmonyPatch(MethodType.Constructor, new[] { typeof(string), typeof(Hero), typeof(Hero) })]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> ConstructorTranspiler(IEnumerable<CodeInstruction> instructions) => ReplaceSingleCall(instructions,
        AccessTools.Method(typeof(ChangeGovernorAction), nameof(ChangeGovernorAction.RemoveGovernorOf)),
        AccessTools.Method(typeof(TutorServerMethodsPatches), nameof(RemoveGovernor)));

    private static void RemoveGovernor(Hero hero)
    {
        if (ModInformation.IsServer) ChangeGovernorAction.RemoveGovernorOf(hero);
    }

    private static IEnumerable<CodeInstruction> ReplaceSingleCall(IEnumerable<CodeInstruction> instructions, MethodInfo original, MethodInfo replacement)
    {
        var code = instructions.ToList();
        var count = code.Count(instruction => instruction.Calls(original));
        if (count != 1) throw new InvalidOperationException($"Expected one Tutor call to {original.Name}, found {count}.");
        return code.MethodReplacer(original, replacement);
    }
}
