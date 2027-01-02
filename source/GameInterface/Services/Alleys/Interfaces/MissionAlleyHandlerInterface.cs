using SandBox;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Alleys.Interfaces;

public interface IMissionAlleyHandlerInterface : IGameAbstraction
{
    void RefreshThugs();
    void AddRivalThug(Agent agent);
}

/// <summary>Keeps vanilla's alley caches in step with the population pass and late puppet spawns.</summary>
public sealed class MissionAlleyHandlerInterface : IMissionAlleyHandlerInterface
{
    public void RefreshThugs()
    {
        var handler = Mission.Current.GetMissionBehavior<MissionAlleyHandler>();
        if (handler != null) handler._agentCachesInitialized = false;
    }

    public void AddRivalThug(Agent agent)
    {
        var navigator = agent.GetComponent<CampaignAgentComponent>()?.AgentNavigator;
        // Vanilla's first tick often runs before the host's spawn batch.
        var alley = navigator?.MemberOfAlley;
        if (alley == null || alley.Owner == Hero.MainHero) return;
        var handler = Mission.Current.GetMissionBehavior<MissionAlleyHandler>();
        if (handler?._agentCachesInitialized == true)
        {
            handler._rivalThugAgentsAndAgentNavigators[agent] = navigator;
            if (!handler._conversationTriggeredAlleys.ContainsKey(alley))
                handler._conversationTriggeredAlleys.Add(alley, false);
        }
    }
}
