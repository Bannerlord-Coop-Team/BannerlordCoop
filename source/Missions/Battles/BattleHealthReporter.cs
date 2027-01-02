using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Reports survivors by original party and seed, including troops no longer on the field.</summary>
public interface IBattleHealthReporter : IDisposable
{
    /// <summary>Retain a routed survivor on its supplier before it leaves the agent registry.</summary>
    void RecordOwnedRout(Agent agent);
    void RecordPuppetRout(Agent agent);

    /// <summary>Retain holder health before withdrawal, including the successor's observed copy.</summary>
    void RecordWithdrawnHealth(Agent agent);
    void ReportFinalHealth();
}

public sealed class BattleHealthReporter : IBattleHealthReporter
{
    private readonly INetwork relayNetwork;
    private readonly IMessageBroker messageBroker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IArmyAgentLookup armyMembership;
    private readonly Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers;
    private bool healthReported;
    private readonly Dictionary<string, Dictionary<int, float>> healthByParty = new();
    private readonly Dictionary<string, Dictionary<int, float>> routedByParty = new();
    private readonly Dictionary<string, Dictionary<int, float>> withdrawnByParty = new();

    public BattleHealthReporter(INetwork relayNetwork, IMessageBroker messageBroker, IBattleSession session,
        INetworkAgentRegistry registry, IArmyAgentLookup armyMembership, Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers)
    {
        this.relayNetwork = relayNetwork;
        this.messageBroker = messageBroker;
        this.session = session;
        this.registry = registry;
        this.armyMembership = armyMembership;
        this.suppliers = suppliers;

        messageBroker.Subscribe<NetworkRequestBattleTroopHealth>(Handle_HealthRequest);
        messageBroker.Subscribe<NetworkBattleTroopHealthCollected>(Handle_HealthCollected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestBattleTroopHealth>(Handle_HealthRequest);
        messageBroker.Unsubscribe<NetworkBattleTroopHealthCollected>(Handle_HealthCollected);
    }

    public void RecordOwnedRout(Agent agent)
    {
        if (healthReported || agent?.Origin is not CoopAgentOrigin origin) return;
        origin.OnMissionEnded(agent.Health, ownsHealth: true);
        RecordRout(origin, agent.Health, ownsHealth: true);
    }

    public void RecordPuppetRout(Agent agent)
    {
        if (healthReported || agent?.Origin is not CoopAgentOrigin origin) return;
        RecordRout(origin, agent.Health, ownsHealth: false);
    }

    // Hero callbacks follow simulation. Army roster health always follows the original supplier.
    private bool ReportsHealth(string partyId, bool ownsHealth, IReadOnlyList<CoopTroopSupplier> currentSuppliers)
    {
        if (!armyMembership.IsArmyParty(partyId)) return ownsHealth;
        foreach (var supplier in currentSuppliers)
            if (supplier.ContainsParty(partyId)) return true;
        return false;
    }

    private void RecordRout(CoopAgentOrigin origin, float health, bool ownsHealth)
    {
        if (!(health > 0f) || origin.MapEventPartyId == null) return;
        if (!ReportsHealth(origin.MapEventPartyId, ownsHealth, suppliers(session.InstanceId))) return;
        HealthFor(healthByParty, origin.MapEventPartyId)[origin.UniqueSeed] = health;
        HealthFor(routedByParty, origin.MapEventPartyId)[origin.UniqueSeed] = health;
    }

    private static Dictionary<int, float> HealthFor(Dictionary<string, Dictionary<int, float>> store, string partyId)
    {
        if (!store.TryGetValue(partyId, out var health))
            store[partyId] = health = new Dictionary<int, float>();
        return health;
    }

    public void RecordWithdrawnHealth(Agent agent)
    {
        if (healthReported || agent?.Origin is not CoopAgentOrigin origin || origin.MapEventPartyId == null) return;
        if (!agent.IsActive() || !(agent.Health > 0f) || !registry.TryGetAgentInfo(agent, out var info)) return;
        bool needsRecord = info.CurrentAuthority == session.HostControllerId || armyMembership.IsArmyParty(origin.MapEventPartyId);
        if (!needsRecord) return;

        // A successor needs its last observed holder health if that holder drops before replying.
        HealthFor(withdrawnByParty, origin.MapEventPartyId)[origin.UniqueSeed] = agent.Health;
        if (session.IsOwn(info.CurrentAuthority)) RecordOwnedRout(agent);
    }

    private void Handle_HealthRequest(MessagePayload<NetworkRequestBattleTroopHealth> payload)
    {
        if (ModInformation.IsServer) return;
        var request = payload.What;
        GameThread.RunSafe(() =>
        {
            if (healthReported || !session.HasInstance || request.MapEventId != session.InstanceId
                || !session.IsLocalHost || request.SnapshotId == Guid.Empty || request.PartyIds == null) return;
            foreach (var partyId in request.PartyIds)
                if (!string.IsNullOrEmpty(partyId)) SendHealthSnapshot(partyId, request.SnapshotId);
        }, context: nameof(Handle_HealthRequest));
    }

    private void SendHealthSnapshot(string partyId, Guid snapshotId)
    {
        var routed = routedByParty.TryGetValue(partyId, out var saved)
            ? new Dictionary<int, float>(saved) : new Dictionary<int, float>();
        if (withdrawnByParty.TryGetValue(partyId, out var withdrawn))
            foreach (var value in withdrawn) routed[value.Key] = value.Value;

        // After a disconnect the host can supply an army party another captain still commands.
        IEnumerable<CoopAgentInfo> agents;
        if (armyMembership.IsArmyParty(partyId))
            agents = registry.GetControllerIds().SelectMany(registry.GetAgents);
        else
            agents = registry.GetAgents(session.OwnControllerId);

        var survivors = new Dictionary<int, float>(routed);
        foreach (var info in agents)
        {
            var agent = info.Agent;
            if (agent?.Origin is CoopAgentOrigin origin && origin.MapEventPartyId == partyId
                && agent.IsActive() && agent.Health > 0f)
                survivors[origin.UniqueSeed] = agent.Health;
        }
        relayNetwork.SendAll(new NetworkBattleTroopHealth(session.InstanceId, partyId, survivors, 0, routed, snapshotId));
        ForgetWithdrawnHealth(partyId);
    }

    private void Handle_HealthCollected(MessagePayload<NetworkBattleTroopHealthCollected> payload)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() =>
        {
            if (payload.What.MapEventId != session.InstanceId || payload.What.PartyIds == null) return;
            foreach (var partyId in payload.What.PartyIds)
                if (partyId != null) ForgetWithdrawnHealth(partyId);
        }, context: nameof(Handle_HealthCollected));
    }

    private void ForgetWithdrawnHealth(string partyId)
    {
        healthByParty.Remove(partyId);
        routedByParty.Remove(partyId);
        withdrawnByParty.Remove(partyId);
    }

    public void ReportFinalHealth()
    {
        if (healthReported || !session.HasInstance) return;
        healthReported = true;
        var committedByParty = new Dictionary<string, int>();
        var currentSuppliers = suppliers(session.InstanceId);
        foreach (var supplier in currentSuppliers)
        {
            foreach (var (partyId, committed) in supplier.GetCommittedSupplyByParty())
            {
                // Even parties with no survivors must report their committed count.
                HealthFor(healthByParty, partyId);
                committedByParty[partyId] = committed;
            }
        }

        if (session.IsLocalHost) MergeWithdrawnHealth();
        RecordLiveAgents(currentSuppliers);

        foreach (var party in healthByParty)
            relayNetwork.SendAll(new NetworkBattleTroopHealth(session.InstanceId, party.Key, party.Value,
                committedByParty.TryGetValue(party.Key, out var committed) ? committed : 0,
                routedByParty.TryGetValue(party.Key, out var routed) ? routed : null));
    }

    private void MergeWithdrawnHealth()
    {
        foreach (var party in withdrawnByParty)
        {
            var survivors = HealthFor(healthByParty, party.Key);
            var routed = HealthFor(routedByParty, party.Key);
            foreach (var value in party.Value)
                survivors[value.Key] = routed[value.Key] = value.Value;
        }
    }

    private void RecordLiveAgents(IReadOnlyList<CoopTroopSupplier> currentSuppliers)
    {
        foreach (var controllerId in registry.GetControllerIds())
        {
            foreach (var info in registry.GetAgents(controllerId))
            {
                var agent = info.Agent;
                if (agent?.Origin is not CoopAgentOrigin origin) continue;
                bool ownsHealth = info.CurrentAuthority == session.OwnControllerId;
                // Seal puppet callbacks too, before registry teardown removes the authority probe.
                origin.OnMissionEnded(agent.Health, ownsHealth);
                if (!agent.IsActive() || !(agent.Health > 0f) || origin.MapEventPartyId == null) continue;
                if (!ReportsHealth(origin.MapEventPartyId, ownsHealth, currentSuppliers)) continue;
                HealthFor(healthByParty, origin.MapEventPartyId)[origin.UniqueSeed] = agent.Health;
            }
        }
    }
}
