using Common;
using HarmonyLib;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class TutorConsequencesPatches
{
    // Vanilla's training goal, in skill points gained
    private const int TargetSkillGain = 30;

    [HarmonyPatch(nameof(Quest.QuestAcceptedConsequences))]
    [HarmonyPrefix]
    private static bool AcceptPrefix(Quest __instance)
    {
        if (__instance._startQuestLog != null) return false;
        if (ModInformation.IsServer) return true;
        // The server adds the pupil to the clan and party and grants the focus, so the owner only starts the quest and its log
        __instance.StartQuest();
        __instance._youngHeroBeginningSkillPoints = __instance._youngHero.HeroDeveloper.GetTotalSkillPoints();
        __instance._targetSkillGain = __instance._youngHeroBeginningSkillPoints + TargetSkillGain;
        var task = new TextObject("{=8GbGTDtL}{YOUNG_HERO.LINK}'s experience progress");
        Helpers.StringHelpers.SetCharacterProperties("YOUNG_HERO", __instance._youngHero.CharacterObject, task);
        __instance._startQuestLog = __instance.AddDiscreteLog(__instance.PlayerStartsQuestLogText, task, 0, TargetSkillGain);
        __instance._checkForMissionEnd = true;
        foreach (var skill in Skills.All) __instance._oldSkillValues[skill] = __instance._youngHero.GetSkillValue(skill);
        return false;
    }

    [HarmonyPatch(nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizePrefix(Quest __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsClient) return false;
        // Nothing was given to the pupil before the quest was accepted
        if (__instance._startQuestLog == null) return false;
        if (ContainerProvider.TryResolve<ILordsNeedsTutorProgress>(out var progress)) progress.SendJournal(__instance);
        if (ContainerProvider.TryResolve<ILordsNeedsTutorService>(out var tutor)) __state = tutor.EnterFinalizeScope(__instance);
        return true;
    }

    [HarmonyPatch(nameof(Quest.OnFinalize))]
    [HarmonyFinalizer]
    private static void FinalizeFinalizer(IDisposable __state) => __state?.Dispose();

    [HarmonyPatch(nameof(Quest.OnTimedOut))]
    [HarmonyPrefix]
    private static bool TimeoutPrefix(Quest __instance)
    {
        if (ModInformation.IsServer)
        {
            __instance.AddLog(__instance.FailTimedOutQuestLogText);
            __instance.RelationshipChangeWithQuestGiver = -10;
            __instance._showQuestFailedConversation = true;
        }
        else if (Settlement.CurrentSettlement == null && PlayerEncounter.Current == null && MapEvent.PlayerMapEvent == null &&
            GameStateManager.Current.ActiveState is MapState)
        {
            CampaignMapConversation.OpenConversation(new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty),
                new ConversationCharacterData(__instance._youngHero.CharacterObject, PartyBase.MainParty));
        }
        return false;
    }

    [HarmonyPatch(nameof(Quest.OnCompleteWithSuccess))]
    [HarmonyPrefix]
    private static void SuccessLogPrefix(Quest __instance)
    {
        if (ModInformation.IsServer) __instance.AddLog(__instance.SuccessQuestLogText);
    }

    [HarmonyPatch(nameof(Quest.QuestCompletedWithSuccessAfterConversation))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> RewardTranspiler(IEnumerable<CodeInstruction> instructions) => instructions.MethodReplacer(
        AccessTools.Method(typeof(MBInformationManager), nameof(MBInformationManager.AddQuickInformation)),
        AccessTools.Method(typeof(TutorConsequencesPatches), nameof(NotifyReward)));

    private static void NotifyReward(TextObject message, int priority, BasicCharacterObject character, Equipment equipment, string sound)
    {
        if (ModInformation.IsServer && ContainerProvider.TryResolve<ILordsNeedsTutorProgress>(out var progress)) progress.NotifyReward(message);
    }

    [HarmonyPatch(MethodType.Constructor, new[] { typeof(string), typeof(Hero), typeof(Hero) })]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> ConstructorTranspiler(IEnumerable<CodeInstruction> instructions) => instructions.MethodReplacer(
        AccessTools.Method(typeof(ChangeGovernorAction), nameof(ChangeGovernorAction.RemoveGovernorOf)),
        AccessTools.Method(typeof(TutorConsequencesPatches), nameof(RemoveGovernor)));

    private static void RemoveGovernor(Hero hero)
    {
        if (ModInformation.IsServer) ChangeGovernorAction.RemoveGovernorOf(hero);
    }
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(QuestBase), nameof(QuestBase.StartQuest))]
internal class TutorMirrorStartPatch
{
    private static bool Prefix(QuestBase __instance) => __instance is not Quest || ModInformation.IsClient;
}
