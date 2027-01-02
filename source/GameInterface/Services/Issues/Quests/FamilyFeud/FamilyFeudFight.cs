using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations.Patches;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>One admission attempt. Only a grant changes the fighters.</summary>
internal sealed class FamilyFeudFight
{
    private const float TalkDistance = 7f;
    private const float GangDefensiveness = 2f;
    private const float FightHealth = 350f;

    // Only retain the delegate and setup for the current mission. The saved quest owns all campaign state.
    private static readonly ConditionalWeakTable<Quest, FamilyFeudFight> Attempts = new();
    private readonly Quest quest;
    private readonly ILocationFight fight;
    private readonly Agent player;
    private Team previousTeam;
    private readonly List<Agent> opponents;
    private readonly List<(Agent Agent, float Defensiveness)> defenders = new();
    private readonly List<(Agent Agent, float Health, float BaseLimit, float Limit)> health = new();

    public FamilyFeudFight(Quest quest, ILocationFight fight, Agent player, List<Agent> opponents)
    {
        this.quest = quest;
        this.fight = fight;
        this.player = player;
        this.opponents = opponents;
    }

    public static bool InProgress(Quest quest) => Attempts.TryGetValue(quest, out _);

    public static void Cancel(Quest quest)
    {
        if (!Attempts.TryGetValue(quest, out var attempt)) return;
        attempt.Unsubscribe();
        try
        {
            // Cancel hands the NPC back to the host. The starter won't receive the server's snapshot.
            if (Mission.Current != null) attempt.Restore();
        }
        finally
        {
            attempt.fight.Cancel(attempt.Finished);
        }
    }

    public void Start(bool betray)
    {
        Attempts.Add(quest, this);
        var allies = new List<Agent> { quest._culpritAgent };
        if (!betray) allies.Add(player);

        fight.StartRefused += Refused;
        CampaignEvents.OnMissionEndedEvent.AddNonSerializedListener(this, MissionEnded);
        // The server needs the original health in Start if the starter leaves before the first hit.
        fight.Request(allies, opponents, finish =>
        {
            quest._notableAgent = opponents[0];
            if (betray)
            {
                previousTeam = player.Team;
                player.SetTeam(Mission.Current.SpectatorTeam, sync: false);
            }
            else
            {
                foreach (var agent in opponents)
                {
                    defenders.Add((agent, agent.Defensiveness));
                    agent.Defensiveness = GangDefensiveness;
                }
                RaiseHealth(quest._culpritAgent);
            }
            RaiseHealth(quest._notableAgent);
            Mission.Current.GetMissionBehavior<MissionFightHandler>().StartCustomFight(allies, opponents,
                dropWeapons: false, isItemUseDisabled: false, finish);
        }, Finished);
    }

    private void RaiseHealth(Agent agent)
    {
        health.Add((agent, agent.Health, agent.BaseHealthLimit, agent.HealthLimit));
        agent.Health = FightHealth;
        agent.BaseHealthLimit = FightHealth;
        agent.HealthLimit = FightHealth;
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
        if (previousTeam != null && !player._isDeleted && player.IsActive() && player.Team == Mission.Current.SpectatorTeam)
            player.SetTeam(previousTeam, sync: false);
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
        var notableCanTalk = Agent.Main != null && notable?._isDeleted == false && notable.IsActive() &&
            notable.Position.DistanceSquared(Agent.Main.Position) < TalkDistance * TalkDistance;
        if (notableCanTalk)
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
