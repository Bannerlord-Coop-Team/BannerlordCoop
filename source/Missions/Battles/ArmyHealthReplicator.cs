using Common;
using Common.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using Missions.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Observes actual nonlethal losses, including damage outside the routed blow path.</summary>
[HarmonyPatchCategory(MissionModule.ArmyPatchCategory)]
[HarmonyPatch]
internal static class ArmyHealthPatches
{
    [HarmonyPrefix, HarmonyPatch(typeof(Agent), nameof(Agent.Health), MethodType.Setter)]
    private static void BeforeHealthChange(Agent __instance, out float __state) => __state = __instance.Health;

    [HarmonyPostfix, HarmonyPatch(typeof(Agent), nameof(Agent.Health), MethodType.Setter)]
    private static void HealthChanged(Agent __instance, float __state)
    {
        if (__instance.Health > 0 && __instance.Health < __state)
            Mission.Current?.GetMissionBehavior<CoopBattleController>()?.ArmyHealth.SendHealth(__instance, __state - __instance.Health);
    }
}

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
    private readonly IArmyMembership membership;
    private readonly Func<bool> isActive;
    private readonly Dictionary<Guid, float> pendingHealth = new();
    private bool applyingHealth;
    private bool disposed;

    public ArmyHealthReplicator(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IArmyMembership membership, Func<bool> isActive)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.membership = membership;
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
        var rider = agent.IsMount ? agent.RiderAgent : agent;
        if (rider?.Origin is not CoopAgentOrigin origin || !membership.IsArmyParty(origin.MapEventPartyId)) return;
        network.SendAll(new NetworkArmyHealth(session.InstanceId, info.AgentId, agent.Health, damage, info.AuthorityRevision));
    }

    // The outgoing owner's last damage can cross the host decision and the next owner's first hit.
    // Ordered delivery applies each loss once. A spawn already includes damage before its snapshot.
    private void Handle_Health(MessagePayload<NetworkArmyHealth> payload)
    {
        GameThread.RunSafe(() =>
        {
            var update = payload.What;
            if (disposed || update.InstanceId != session.InstanceId || !(update.Health > 0)) return;
            if (registry.TryGetAgentInfo(update.AgentId, out var info)) ApplyHealth(info, info.Agent.Health - update.Damage, update.Revision);
            else if (!pendingHealth.TryGetValue(update.AgentId, out var hp) || update.Health < hp)
                pendingHealth[update.AgentId] = update.Health;
        }, context: nameof(Handle_Health));
    }

    private void ApplyHealth(CoopAgentInfo info, float health, long revision = 0)
    {
        if (!info.Agent.IsActive() || info.Agent.Health <= health) return;
        // The two individually nonlethal hits can be lethal together. Let the current simulator
        // report the death once, using native last-hit attribution, while puppets await its death message.
        if (health < 1)
        {
            if (info.AuthorityRevision >= revision && session.IsOwn(info.CurrentAuthority)) info.Agent.Die(new Blow(-1));
            return;
        }

        applyingHealth = true;
        try { info.Agent.Health = health; }
        finally { applyingHealth = false; }
    }
}
