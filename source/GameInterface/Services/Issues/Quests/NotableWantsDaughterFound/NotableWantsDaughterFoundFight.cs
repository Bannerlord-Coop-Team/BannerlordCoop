using GameInterface.Services.Locations;
using SandBox;
using SandBox.Missions.AgentBehaviors;
using SandBox.Missions.MissionLogics;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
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
    private readonly List<(Agent Agent, Team Team, FollowAgentBehavior Follow, Agent Target)> followers = new();
    private ILocationFight fight;
    private Quest quest;
    private Agent rogue;
    private float health;
    private float defensiveness;

    public bool Prepare(Quest quest, ILocationFight fight, bool duel)
    {
        if (this.fight != null || fight.Busy || Agent.Main == null ||
            quest._rogueAgent == null || quest._rogueAgent._isDeleted || !quest._rogueAgent.IsActive()) return false;

        if (duel)
        {
            var nearby = new MBList<Agent>();
            foreach (var agent in Mission.Current.GetNearbyAgents(Agent.Main.Position.AsVec2, 30f, nearby))
            {
                foreach (var companion in Hero.MainHero.CompanionsInParty)
                {
                    if (agent.Character != companion.CharacterObject) continue;
                    var daily = agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.GetBehaviorGroup<DailyBehaviorGroup>();
                    var follow = daily?.GetActiveBehavior() as FollowAgentBehavior;
                    followers.Add((agent, agent.Team, follow, follow?._selectedAgent));
                    break;
                }
            }
        }

        this.quest = quest;
        this.fight = fight;
        rogue = quest._rogueAgent;
        health = rogue.Health;
        defensiveness = rogue.Defensiveness;
        fight.StartRefused += Refused;
        return true;
    }

    private void Refused(MissionFightHandler.OnFightEndDelegate callback)
    {
        if (quest == null || callback != quest.StartConversationAfterFight) return;

        if (!rogue._isDeleted && rogue.IsActive())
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
                if (follower.Agent._isDeleted || !follower.Agent.IsActive()) continue;
                follower.Agent.SetTeam(follower.Team, sync: false);
                if (follower.Target != null && !follower.Target._isDeleted && follower.Target.IsActive())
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
