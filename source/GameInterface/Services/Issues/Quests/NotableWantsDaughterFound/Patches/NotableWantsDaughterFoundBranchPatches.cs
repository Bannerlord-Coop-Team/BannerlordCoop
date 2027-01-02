using Common;
using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;
using Branch = GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.NotableWantsDaughterFoundBranch;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Leave the village dialogue on its owner and send only the result to the server.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class NotableWantsDaughterFoundBranchPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<NotableWantsDaughterFoundBranchPatches>();

    [HarmonyPatch(nameof(Quest.OnMissionEnded))]
    [HarmonyPrefix]
    private static bool EndMission(Quest __instance)
    {
        if (!__instance.IsOngoing || !__instance._isQuestTargetMission) return false;

        __instance._daughterAgent = null;
        __instance._rogueAgent = null;
        // The shared location removes its exact entries on mission exit, even for an unfinished search.
        if (__instance._isDaughterPersuaded) Request(__instance, Branch.Persuaded);
        else if (__instance._acceptedDaughtersEscape) Request(__instance, Branch.LetGo);
        else if (__instance._isDaughterCaptured) Request(__instance, Branch.Captured);
        else if (__instance._playerDefeatedByRogue) Request(__instance, Branch.LostFight);
        return false;
    }

    [HarmonyPatch(nameof(Quest.StartConversationAfterFight))]
    [HarmonyPrefix]
    private static bool AfterFight(Quest __instance, bool isPlayerSideWon)
    {
        if (ContainerProvider.TryResolve<INotableWantsDaughterFoundFight>(out var fight)) fight.Finish(__instance);
        if (!__instance.IsOngoing) return false;
        if (!isPlayerSideWon) return true;

        Request(__instance, Branch.WonFight);
        // A removed agent cannot start a conversation. The daughter still answers on the next visit.
        var daughter = __instance._daughterAgent;
        if (Mission.Current?.MainAgent != null && daughter != null && !daughter._isDeleted && daughter.IsActive()) return true;
        __instance._didPlayerBeatRouge = true;
        return false;
    }

    [HarmonyPatch(nameof(Quest.GetDaughterDialogWhenVillageRaid))]
    [HarmonyPostfix]
    private static void RaidDialog(Quest __instance, DialogFlow __result)
    {
        if (ModInformation.IsServer) return;

        var answer = __result.Lines.FirstOrDefault(line => line.Text?.GetID() == "FgSIsasF");
        if (answer == null)
        {
            Logger.Error("Missing the daughter's answer after the raid for {quest}", __instance.StringId);
            return;
        }

        answer.ConsequenceDelegate = () => Campaign.Current.ConversationManager.ConversationEndOneShot += () =>
        {
            __instance._villageIsRaidedTalkWithDaughter = false;
            if (__instance.IsOngoing) Request(__instance, Branch.RescuedAfterRaid);
        };
    }

    // Cancellation can arrive between choosing a line and the end of the conversation.
    [HarmonyPatch(nameof(Quest.PlayerWonTheFight))]
    [HarmonyPrefix]
    private static bool Capture(Quest __instance) => __instance.IsOngoing && Mission.Current != null;

    [HarmonyPatch(nameof(Quest.PlayerAcceptedDaughtersEscape))]
    [HarmonyPrefix]
    private static bool LetGo(Quest __instance) => __instance.IsOngoing;

    [HarmonyPatch(nameof(Quest.OnFinalize))]
    [HarmonyPrefix]
    private static bool FinalizeQuest(Quest __instance)
    {
        // QuestBase removes all trackers afterwards. The mirror has none and may have no party to scout with.
        if (ModInformation.IsServer)
        {
            if (ContainerProvider.TryResolve<NotableWantsDaughterFoundQuestSolutionAcceptStrategy>(out var strategy))
                strategy.RemoveCreatedHeroes(__instance);
            return false;
        }

        if (ContainerProvider.TryResolve<INotableWantsDaughterFoundFight>(out var fight)) fight.Finish(__instance);
        return false;
    }

    private static void Request(Quest quest, Branch branch)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher))
            dispatcher.BeforeQuestBranch(quest, (byte)branch);
    }
}
