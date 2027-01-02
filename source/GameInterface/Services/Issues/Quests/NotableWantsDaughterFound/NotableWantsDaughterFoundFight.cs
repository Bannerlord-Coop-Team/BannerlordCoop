using Common.Logging;
using GameInterface.Services.Locations;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using System.Linq;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Tracks the pending fight until the shared location accepts or refuses it.</summary>
internal interface INotableWantsDaughterFoundFight
{
    bool Prepare(Quest quest, ILocationFight fight, bool duel);
    void Finish(Quest quest);
    void LeaveMission();
}

/// <summary>Remember only this mission's changes made before the shared fight is admitted.</summary>
internal sealed class NotableWantsDaughterFoundFight : INotableWantsDaughterFoundFight, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<NotableWantsDaughterFoundFight>();
    private readonly List<(Agent Agent, Team Team, FollowAgentBehavior Follow, Agent Target)> followers = new();
    private ILocationFight fight;
    private Quest quest;
    private Agent rogue;
    private float health;
    private float defensiveness;

    public bool Prepare(Quest quest, ILocationFight fight, bool duel)
    {
        if (this.fight != null || fight.Busy)
        {
            Logger.Warning("Cannot start the fight for {quest}, another fight is pending or active", quest.StringId);
            return false;
        }
        if (!IsUsable(Agent.Main))
        {
            Logger.Warning("Cannot start the fight for {quest}, the main agent is missing or inactive", quest.StringId);
            return false;
        }
        if (!IsUsable(quest._rogueAgent))
        {
            Logger.Warning("Cannot start the fight for {quest}, the rogue is missing or inactive", quest.StringId);
            return false;
        }

        if (duel) RememberCompanions();

        this.quest = quest;
        this.fight = fight;
        rogue = quest._rogueAgent;
        health = rogue.Health;
        defensiveness = rogue.Defensiveness;
        fight.StartRefused += Refused;
        return true;
    }

    private static bool IsUsable(Agent agent) => agent != null && !agent._isDeleted && agent.IsActive();

    private void RememberCompanions()
    {
        var companions = Hero.MainHero.CompanionsInParty.Select(hero => hero.CharacterObject).ToArray();
        foreach (var agent in Mission.Current.Agents)
        {
            if (!IsUsable(agent) || !companions.Any(character => character == agent.Character)) continue;

            var daily = agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.GetBehaviorGroup<DailyBehaviorGroup>();
            var follow = daily?.GetActiveBehavior() as FollowAgentBehavior;
            followers.Add((agent, agent.Team, follow, follow?._selectedAgent));
        }
    }

    private void Refused(MissionFightHandler.OnFightEndDelegate callback)
    {
        if (quest == null || callback != quest.StartConversationAfterFight) return;

        Logger.Warning("The shared location refused the fight for {quest}, restoring the participants", quest.StringId);
        if (IsUsable(rogue))
        {
            rogue.Health = health;
            rogue.Defensiveness = defensiveness;
        }
        Finish(quest);
    }

    public void Finish(Quest quest)
    {
        if (quest != this.quest) return;

        try
        {
            if (!quest.IsOngoing) fight.WithdrawPending(quest.StartConversationAfterFight);
            foreach (var follower in followers)
            {
                if (!IsUsable(follower.Agent)) continue;
                follower.Agent.SetTeam(follower.Team, sync: false);
                if (IsUsable(follower.Target))
                    follower.Follow.SetTargetAgent(follower.Target);
            }
        }
        finally
        {
            LeaveMission();
        }
    }

    public void LeaveMission()
    {
        if (fight != null) fight.StartRefused -= Refused;
        fight = null;
        quest = null;
        rogue = null;
        followers.Clear();
    }

    public void Dispose() => LeaveMission();
}
