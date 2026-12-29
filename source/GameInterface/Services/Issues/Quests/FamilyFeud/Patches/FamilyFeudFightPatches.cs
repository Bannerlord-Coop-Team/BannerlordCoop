using Common;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Patches;
using HarmonyLib;
using SandBox.Conversation.MissionLogics;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using System.Linq;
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
        if (!__instance.IsOngoing || Mission.Current == null) return false;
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

    public void Start(bool betray)
    {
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
        Mission.Current.GetMissionBehavior<MissionFightHandler>().StartCustomFight(allies, opponents,
            dropWeapons: false, isItemUseDisabled: false, Finished);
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
        if (Mission.Current == null) return;
        if (!quest.IsOngoing)
        {
            Restore();
            return;
        }

        // Vanilla's hit listener can end the fight with a knockdown even when playerSideWon is false.
        var notable = quest._notableAgent;
        if (Agent.Main != null && notable?._isDeleted == false && notable.IsActive() &&
            notable.Position.DistanceSquared(Agent.Main.Position) < 49f)
            MissionConversationLogic.Current.StartConversation(notable, setActionsInstantly: false);
        else if (quest._isNotableKnockedDownInMissionFight)
            quest.PlayerAndCulpritKnockedDownNotableQuestSuccess();
        else
            quest.CulpritDiedInNotableFightFail();
    }

    private void MissionEnded(IMission mission) => Unsubscribe();

    private void Unsubscribe()
    {
        fight.StartRefused -= Refused;
        CampaignEvents.OnMissionEndedEvent.ClearListeners(this);
    }
}
