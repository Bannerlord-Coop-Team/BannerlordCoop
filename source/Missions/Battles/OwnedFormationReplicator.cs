using Common.Messaging;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// Queues formation changes for locally controlled battle agents and sends the latest membership per agent.
/// A successful panic covers only the corresponding native formation clear.
/// </summary>
public interface IOwnedFormationReplicator : IDisposable
{
    /// <summary>Subscribe once with the controller's session, deployment state and mission registries.</summary>
    void Bind(ICoopMissionComponent coopMissionComponent, IBattleSession session, IBattleDeploymentCoordinator deployment);

    /// <summary>The hull id shared by spawn records and formation updates, or empty for agents off a ship.</summary>
    Guid GetCrewShipId(Agent agent);

    /// <summary>[Owner, game thread] Send the latest queued formation for each changed agent.</summary>
    void FlushPendingFormations();

    /// <summary>[Owner, game thread] Send one agent's queued formation ahead of its panic.</summary>
    void FlushPendingFormationOf(Agent agent);

    /// <summary>
    /// [Owner, game thread] Record the panic send outcome before native <c>Agent.OnFleeing</c> runs.
    /// Coverage ends when this agent's native formation clear arrives or at the next <see cref="FlushPendingFormations"/>.
    /// </summary>
    void SetFleeingClearCovered(Agent agent, bool covered);
}

/// <inheritdoc cref="IOwnedFormationReplicator"/>
public class OwnedFormationReplicator : IOwnedFormationReplicator
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly IBattlePlayerPartyResolver playerParties;
    private ICoopMissionComponent coopMissionComponent;
    private IBattleSession session;
    private IBattleDeploymentCoordinator deployment;
    private readonly HashSet<Agent> pendingFormations = new HashSet<Agent>();
    private Agent fleeingClearCoveredAgent;

    public OwnedFormationReplicator(IBattleNetwork network, IMessageBroker messageBroker, IBattlePlayerPartyResolver playerParties)
    {
        this.network = network;
        this.messageBroker = messageBroker;
        this.playerParties = playerParties;
    }

    public void Bind(ICoopMissionComponent coopMissionComponent, IBattleSession session, IBattleDeploymentCoordinator deployment)
    {
        this.coopMissionComponent = coopMissionComponent;
        this.session = session;
        this.deployment = deployment;

        messageBroker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        messageBroker.Subscribe<BattleAgentFleeingFormationCleared>(Handle_FleeingFormationCleared);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        messageBroker.Unsubscribe<BattleAgentFleeingFormationCleared>(Handle_FleeingFormationCleared);
        pendingFormations.Clear();
        fleeingClearCoveredAgent = null;
    }

    public Guid GetCrewShipId(Agent agent)
    {
        return coopMissionComponent.ShipRegistry != null &&
               coopMissionComponent.ShipRegistry.TryGetByFormation(agent.Formation, out var ship)
            ? ship.ShipId
            : Guid.Empty;
    }

    private void Handle_FormationChanged(MessagePayload<BattleAgentFormationChanged> payload)
    {
        var agent = payload.What.Agent;
        if (coopMissionComponent.AgentRegistry.TryGetAgentInfo(agent, out var info)
            && info.CurrentAuthority == session.OwnControllerId)
            pendingFormations.Add(agent);
    }

    public void SetFleeingClearCovered(Agent agent, bool covered) => fleeingClearCoveredAgent = covered ? agent : null;

    private void Handle_FleeingFormationCleared(MessagePayload<BattleAgentFleeingFormationCleared> payload)
    {
        if (payload.What.Agent != fleeingClearCoveredAgent) return;
        fleeingClearCoveredAgent = null;
        pendingFormations.Remove(payload.What.Agent);
    }

    public void FlushPendingFormations()
    {
        // Expire coverage when a direct behavior call never reaches the native clear.
        fleeingClearCoveredAgent = null;
        if (pendingFormations.Count == 0) return;

        var updates = new List<BattleAgentFormationData>();
        foreach (var agent in pendingFormations)
        {
            var update = BuildFormationUpdate(agent);
            if (update == null) continue;

            updates.Add(update);
            if (updates.Count == NetworkBattleAgentFormations.MaxUpdates)
            {
                SendFormations(updates.ToArray());
                updates.Clear();
            }
        }
        pendingFormations.Clear();
        if (updates.Count > 0)
            SendFormations(updates.ToArray());
    }

    public void FlushPendingFormationOf(Agent agent)
    {
        if (!pendingFormations.Contains(agent)) return;

        var update = BuildFormationUpdate(agent);
        if (update != null)
            SendFormations(new[] { update });
        pendingFormations.Remove(agent);
    }

    private void SendFormations(BattleAgentFormationData[] updates) =>
        network.SendAll(new NetworkBattleAgentFormations(session.InstanceId, session.OwnControllerId, updates));

    private BattleAgentFormationData BuildFormationUpdate(Agent agent)
    {
        if (!coopMissionComponent.AgentRegistry.TryGetAgentInfo(agent, out var info)
            || info.CurrentAuthority != session.OwnControllerId || !agent.IsActive()
            || agent.IsMount || !(agent.Character is CharacterObject character)
            || deployment.ShouldWithhold(playerParties.IsLocalPartyAgent(agent, character))) return null;

        return new BattleAgentFormationData(info.AgentId,
            agent.Formation == null ? -1 : (int)agent.Formation.FormationIndex, info.AuthorityRevision, GetCrewShipId(agent));
    }
}
