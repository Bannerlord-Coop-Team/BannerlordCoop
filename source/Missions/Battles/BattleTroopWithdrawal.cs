using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// [Game thread] Takes an agent off a battle's books as a withdrawal, not a casualty: its health is recorded, it leaves the
/// agent registry and its casualty attribution is forgotten. The caller fades it out afterwards.
/// </summary>
public interface IBattleTroopWithdrawal
{
    /// <summary>
    /// Withdraws a registered agent while it is still active, or without its health once the engine deleted it. False when it
    /// is not registered, as after an earlier withdrawal, so a later one records and counts nothing again.
    /// </summary>
    bool Deregister(Agent agent);
}

/// <inheritdoc cref="IBattleTroopWithdrawal"/>
public class BattleTroopWithdrawal : IBattleTroopWithdrawal
{
    private readonly ICoopMissionComponent missionComponent;
    private readonly IBattleHealthReporter healthReporter;
    private readonly ICasualtyAttributionMap casualties;

    public BattleTroopWithdrawal(ICoopMissionComponent missionComponent, IBattleHealthReporter healthReporter,
        ICasualtyAttributionMap casualties)
    {
        this.missionComponent = missionComponent;
        this.healthReporter = healthReporter;
        this.casualties = casualties;
    }

    public bool Deregister(Agent agent)
    {
        var registry = missionComponent.AgentRegistry;
        if (agent == null || !registry.TryGetAgentInfo(agent, out var info)) return false;

        healthReporter.RecordWithdrawnHealth(info.Agent);
        registry.RemoveAgent(info.AgentId);
        casualties.RecordRemoval(info.AgentId);
        return true;
    }
}
