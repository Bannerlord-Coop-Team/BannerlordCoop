using Common;
using Coop.Api.Messaging;
using Missions.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Reconciles health across a change of simulator and late puppet registration.</summary>
public interface IArmyHealthReplicator : IDisposable
{
    void SendHealth(Agent agent, float damage);
    void OnPuppetRegistered(CoopAgentInfo info);
}

/// <summary>Mirrors actual, nonlethal health losses. BattleDamageRouter alone routes blows to the simulator.</summary>
public sealed class ArmyHealthReplicator : IArmyHealthReplicator
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IArmyAgentLookup armyMembership;
    private readonly Func<bool> isActive;
    private readonly Dictionary<Guid, float> pendingHealth = new();
    private bool applyingHealth;
    private bool disposed;

    public ArmyHealthReplicator(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IArmyAgentLookup armyMembership, Func<bool> isActive)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.armyMembership = armyMembership;
        this.isActive = isActive;
        broker.Subscribe<NetworkArmyHealth>(Handle_Health);
    }

    public void Dispose()
    {
        disposed = true;
        broker.Unsubscribe<NetworkArmyHealth>(Handle_Health);
    }

    public void OnPuppetRegistered(CoopAgentInfo info)
    {
        if (!pendingHealth.TryGetValue(info.AgentId, out var health)) return;
        pendingHealth.Remove(info.AgentId);
        ApplyHealth(info, health);
    }

    public void SendHealth(Agent agent, float damage)
    {
        if (disposed || applyingHealth || !isActive()
            || !registry.TryGetAgentInfo(agent, out var info) || !session.IsOwn(info.CurrentAuthority)) return;
        if (!armyMembership.IsArmyAgent(agent)) return;
        network.SendAll(new NetworkArmyHealth(session.InstanceId, info.AgentId, agent.Health, damage, info.AuthorityRevision));
    }

    // The outgoing owner's last damage can cross the host decision and the next owner's first hit.
    private void Handle_Health(MessagePayload<NetworkArmyHealth> payload)
    {
        GameThread.RunSafe(() =>
        {
            var update = payload.What;
            if (disposed || update.InstanceId != session.InstanceId) return;
            if (registry.TryGetAgentInfo(update.AgentId, out var info))
            {
                if (info.Agent != null) ApplyHealth(info, info.Agent.Health - update.Damage, update.Revision);
                return;
            }

            // The spawn snapshot may already include this damage. Keep the lowest absolute health until registration.
            if (!pendingHealth.TryGetValue(update.AgentId, out var hp) || update.Health < hp)
                pendingHealth[update.AgentId] = update.Health;
        }, context: nameof(Handle_Health));
    }

    private void ApplyHealth(CoopAgentInfo info, float health, long revision = 0)
    {
        var agent = info.Agent;
        if (agent == null || !agent.IsActive() || agent.Health <= health) return;
        // The two individually nonlethal hits can be lethal together. Let the current simulator
        // report the death once, using native last-hit attribution, while puppets await its death message.
        if (health < 1)
        {
            // A combined loss has no new attacker to assign to the finishing blow.
            if (info.AuthorityRevision >= revision && session.IsOwn(info.CurrentAuthority)) agent.Die(new Blow(-1));
            return;
        }

        applyingHealth = true;
        try { agent.Health = health; }
        finally { applyingHealth = false; }
    }
}
