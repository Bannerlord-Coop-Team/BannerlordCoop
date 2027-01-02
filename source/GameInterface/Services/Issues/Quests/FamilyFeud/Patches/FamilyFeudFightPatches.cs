using Common.Logging;
using GameInterface.Services.Locations;
using HarmonyLib;
using SandBox.Conversation.MissionLogics;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Keep the native hit listener, but make the setup before StartCustomFight reversible.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class FamilyFeudFightPatches
{
    private const float GangSearchRadius = 30f;
    private static readonly ILogger Logger = LogManager.GetLogger<FamilyFeudFightPatches>();

    [HarmonyPatch(nameof(Quest.OnMissionStarted))]
    [HarmonyPrefix]
    private static bool MissionStarted(Quest __instance) =>
        __instance.IsOngoing && __instance._checkForMissionEvents && PlayerEncounter.LocationEncounter != null;

    [HarmonyPatch(nameof(Quest.PlayerAndCulpritKnockedDownNotableQuestSuccess))]
    [HarmonyPrefix]
    private static bool AfterKnockdown(Quest __instance) => __instance.IsOngoing;

    [HarmonyPatch(nameof(Quest.CulpritDiedInNotableFightFail))]
    [HarmonyPrefix]
    private static bool AfterDeath(Quest __instance) => __instance.IsOngoing;

    [HarmonyPatch(nameof(Quest.HandleAgentBehaviorAfterQuestConversations))]
    [HarmonyPrefix]
    private static bool AfterConversation(Quest __instance) =>
        __instance.IsOngoing && Mission.Current != null && __instance._culpritAgent?._isDeleted == false &&
        PlayerEncounter.LocationEncounter != null;

    [HarmonyPatch(nameof(Quest.StartFightWithNotableGang))]
    [HarmonyPrefix]
    private static bool Start(Quest __instance, bool playerBetrayedCulprit)
    {
        // A conversation-end delegate can outlive the quest or the mission it was started in.
        if (!__instance.IsOngoing || Mission.Current == null || FamilyFeudFight.InProgress(__instance)) return false;
        var fight = ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) ? registry.Current : null;
        if (fight?.Busy == true)
        {
            __instance._playerBetrayedCulprit = false;
            return false;
        }

        var player = Agent.Main;
        var notable = MissionConversationLogic.Current?.ConversationManager.ConversationAgents.FirstOrDefault() as Agent;
        var talkingToNotable = notable?.IsActive() == true && notable.Character == __instance._targetNotable.CharacterObject;
        var culpritPresent = __instance._culpritAgent?.IsActive() == true;
        if (fight == null || player == null || !talkingToNotable || !culpritPresent)
        {
            Logger.Warning("Cannot start {quest} fight, fight available {fight}, player present {player}, talking to notable {notable}, culprit present {culprit}",
                __instance.StringId, fight != null, player != null, talkingToNotable, culpritPresent);
            __instance._playerBetrayedCulprit = false;
            return false;
        }

        var opponents = new List<Agent> { notable };
        foreach (var agent in Mission.Current.GetNearbyAgents(player.Position.AsVec2, GangSearchRadius, new MBList<Agent>()))
            if (agent.Character == __instance._notableGangsterCharacterObject) opponents.Add(agent);

        new FamilyFeudFight(__instance, fight, player, opponents).Start(playerBetrayedCulprit);
        return false;
    }
}
