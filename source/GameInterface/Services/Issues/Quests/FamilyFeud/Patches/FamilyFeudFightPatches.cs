using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations.Patches;
using GameInterface.Services.Locations.Patches;
using HarmonyLib;
using SandBox.Conversation.MissionLogics;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Keep the native hit listener, but make the setup before StartCustomFight reversible.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class FamilyFeudFightPatches
{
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
        var fight = LocationFightPatches.Current;
        var player = Agent.Main;
        var notable = MissionConversationLogic.Current?.ConversationManager.ConversationAgents.FirstOrDefault() as Agent;
        var culprit = __instance._culpritAgent;
        if (fight == null || fight.Busy || player == null || notable?.IsActive() != true ||
            notable.Character != __instance._targetNotable.CharacterObject || culprit?.IsActive() != true)
        {
            __instance._playerBetrayedCulprit = false;
            return false;
        }

        __instance._notableAgent = notable;
        var opponents = new List<Agent> { notable };
        foreach (var agent in Mission.Current.GetNearbyAgents(player.Position.AsVec2, 30f, new MBList<Agent>()))
            if (agent.Character == __instance._notableGangsterCharacterObject) opponents.Add(agent);

        new FamilyFeudFight(__instance, fight, player, opponents).Start(playerBetrayedCulprit);
        return false;
    }
}

/// <summary>One admission attempt. A refusal restores only the changes made by this conversation.</summary>
internal sealed class FamilyFeudFight
{
    // Only retain the delegate and setup for the current mission. The saved quest owns all campaign state.
    private static readonly ConditionalWeakTable<Quest, FamilyFeudFight> Attempts = new();
    private readonly Quest quest;
    private readonly ILocationFight fight;
    private readonly Agent player;
    private readonly Team team;
    private readonly List<Agent> opponents;
    private readonly List<(Agent Agent, float Defensiveness)> defenders = new();
    private readonly List<(Agent Agent, float Health, float BaseLimit, float Limit)> health = new();

    public FamilyFeudFight(Quest quest, ILocationFight fight, Agent player, List<Agent> opponents)
    {
        this.quest = quest;
        this.fight = fight;
        this.player = player;
        team = player.Team;
        this.opponents = opponents;
    }

    public static bool InProgress(Quest quest) => Attempts.TryGetValue(quest, out _);

    public static void Cancel(Quest quest)
    {
        if (!Attempts.TryGetValue(quest, out var attempt)) return;
        attempt.fight.WithdrawPending(attempt.Finished);
        var handler = Mission.Current?.GetMissionBehavior<MissionFightHandler>();
        if (quest._notableAgent != null && handler?.IsThereActiveFight() == true &&
            attempt.fight.CanHit(null, quest._notableAgent))
        {
            // EndFight reports health to spectators before it calls Finished.
            attempt.Restore();
            handler._finishTimer = null;
            handler.EndFight();
            return;
        }

        attempt.Unsubscribe();
        if (Mission.Current != null) attempt.Restore();
    }

    public void Start(bool betray)
    {
        Attempts.Add(quest, this);
        var allies = new List<Agent> { quest._culpritAgent };
        if (betray) player.SetTeam(Mission.Current.SpectatorTeam, sync: false);
        else
        {
            allies.Add(player);
            foreach (var agent in opponents)
            {
                defenders.Add((agent, agent.Defensiveness));
                agent.Defensiveness = 2f;
            }
            RaiseHealth(quest._culpritAgent);
        }
        RaiseHealth(quest._notableAgent);

        fight.StartRefused += Refused;
        CampaignEvents.OnMissionEndedEvent.AddNonSerializedListener(this, MissionEnded);
        var handler = Mission.Current.GetMissionBehavior<MissionFightHandler>();
        fight.Request(allies, opponents,
            finish => handler.StartCustomFight(allies, opponents, dropWeapons: false, isItemUseDisabled: false, finish),
            Finished, health.ToDictionary(h => h.Agent, h => (h.Health, h.Limit)));
    }

    private void RaiseHealth(Agent agent)
    {
        health.Add((agent, agent.Health, agent.BaseHealthLimit, agent.HealthLimit));
        agent.Health = 350f;
        agent.BaseHealthLimit = 350f;
        agent.HealthLimit = 350f;
    }

    private void Refused(MissionFightHandler.OnFightEndDelegate callback)
    {
        if (callback != Finished) return;
        Unsubscribe();
        Restore();
    }

    private void Restore()
    {
        quest._playerBetrayedCulprit = false;
        quest._notableAgent = null;
        if (!player._isDeleted && player.IsActive() && player.Team == Mission.Current.SpectatorTeam)
            player.SetTeam(team, sync: false);
        foreach (var defender in defenders)
            if (!defender.Agent._isDeleted && defender.Agent.IsActive()) defender.Agent.Defensiveness = defender.Defensiveness;
        foreach (var previous in health)
        {
            if (previous.Agent._isDeleted || !previous.Agent.IsActive()) continue;
            previous.Agent.BaseHealthLimit = previous.BaseLimit;
            previous.Agent.HealthLimit = previous.Limit;
            previous.Agent.Health = previous.Health;
        }
    }

    private void Finished(bool playerSideWon)
    {
        Unsubscribe();
        if (Mission.Current == null || !quest.IsOngoing) return;

        // Vanilla's hit listener can end the fight with a knockdown even when playerSideWon is false.
        var notable = quest._notableAgent;
        if (Agent.Main != null && notable?._isDeleted == false && notable.IsActive() &&
            notable.Position.DistanceSquared(Agent.Main.Position) < 49f)
            LocationConversationPatches.RequestScriptedConversation(notable, () =>
                quest.IsOngoing && quest._notableAgent == notable && !quest._conversationAfterFightIsDone);
        else if (quest._isNotableKnockedDownInMissionFight)
            quest.PlayerAndCulpritKnockedDownNotableQuestSuccess();
        else
            quest.CulpritDiedInNotableFightFail();
    }

    private void MissionEnded(IMission mission)
    {
        fight.WithdrawPending(Finished);
        Unsubscribe();
    }

    private void Unsubscribe()
    {
        Attempts.Remove(quest);
        fight.StartRefused -= Refused;
        CampaignEvents.OnMissionEndedEvent.ClearListeners(this);
    }
}
