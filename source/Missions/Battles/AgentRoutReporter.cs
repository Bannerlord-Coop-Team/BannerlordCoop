using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using Serilog;
using System;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Owner-side rout reporting for a coop battle: when one of OUR authoritative agents routs out
/// (<see cref="BattleAgentRouted"/>, published by <c>BattleAgentRoutedPatch</c>), tell every client to
/// despawn its puppet of it and drop the agent from the registry so the movement handler stops
/// broadcasting it. No roster casualty is sent — routed troops survive the battle.
/// </summary>
public interface IAgentRoutReporter : IDisposable
{
    /// <summary>[Game thread] Broadcast the locally authoritative agent's panic. Returns true when sent.</summary>
    bool TryReportFleeing(Agent agent);
}

/// <inheritdoc cref="IAgentRoutReporter"/>
public class AgentRoutReporter : IAgentRoutReporter
{
    private static readonly ILogger Logger = LogManager.GetLogger<AgentRoutReporter>();

    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly ICoopMissionComponent coopMissionComponent;
    private readonly IBattleSession session;
    private readonly ICasualtyAttributionMap casualties;
    private readonly IBattleHealthReporter healthReporter;

    public AgentRoutReporter(
        IBattleNetwork network,
        IMessageBroker messageBroker,
        ICoopMissionComponent coopMissionComponent,
        IBattleSession session,
        ICasualtyAttributionMap casualties,
        IBattleHealthReporter healthReporter)
    {
        this.network = network;
        this.messageBroker = messageBroker;
        this.coopMissionComponent = coopMissionComponent;
        this.session = session;
        this.casualties = casualties;
        this.healthReporter = healthReporter;

        messageBroker.Subscribe<BattleAgentRouted>(Handle_BattleAgentRouted);
        messageBroker.Subscribe<BattleAgentRetreatChanged>(Handle_BattleAgentRetreatChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<BattleAgentRouted>(Handle_BattleAgentRouted);
        messageBroker.Unsubscribe<BattleAgentRetreatChanged>(Handle_BattleAgentRetreatChanged);
    }

    /// <summary>
    /// Whether a routed removal is a battlefield rout. A leaving client's teardown also removes agents as routed (the
    /// naval ships logic removes every hull with its crew in <c>OnEndMission</c>); peers must not despawn those, because
    /// the departure path decides which of them withdraw and which the successor adopts.
    /// </summary>
    internal static bool IsBattlefieldRout(Mission.State missionState) => missionState == Mission.State.Continuing;

    public bool TryReportFleeing(Agent agent)
    {
        if (!coopMissionComponent.AgentRegistry.TryGetAgentInfo(agent, out var info)) return false;
        if (info.CurrentAuthority != session.OwnControllerId) return false;

        Logger.Debug("[BattleSync] Broadcasting fleeing state of agent {AgentId} to the battle mesh", info.AgentId);
        network.SendAll(new NetworkBattleAgentFleeing(info.AgentId, info.AuthorityRevision));
        return true;
    }

    // Tells peers an owned troop's retreat flag changed. Authority is read here on the game thread, so a new owner reports its rallies.
    private void Handle_BattleAgentRetreatChanged(MessagePayload<BattleAgentRetreatChanged> payload)
    {
        var change = payload.What;
        if (!change.Agent.IsHuman) return;
        if (!coopMissionComponent.AgentRegistry.TryGetAgentInfo(change.Agent, out var info)) return;
        if (info.CurrentAuthority != session.OwnControllerId) return;

        network.SendAll(new NetworkBattleAgentRetreatState(info.AgentId, change.IsRunningAway, info.AuthorityRevision));
    }

    // Published synchronously from Mission.OnAgentRemoved, so the mission state is the one the removal happened in.
    private void Handle_BattleAgentRouted(MessagePayload<BattleAgentRouted> payload)
    {
        var mission = payload.What.Agent?.Mission;
        if (mission == null || !IsBattlefieldRout(mission.CurrentState)) return;

        var registry = coopMissionComponent.AgentRegistry;

        GameThread.RunSafe(() =>
        {
            if (!registry.TryGetAgentInfo(payload.What.Agent, out var info)) return;
            if (info.CurrentAuthority != session.OwnControllerId) return;

            Logger.Debug("[DeathDiag] Broadcasting rout of agent {AgentId} to the battle mesh", info.AgentId);
            network.SendAll(new NetworkBattleAgentRouted(info.AgentId));

            healthReporter.RecordOwnedRout(payload.What.Agent);
            casualties.RecordRemoval(info.AgentId);
            registry.RemoveAgent(info.AgentId);
        });
    }
}
