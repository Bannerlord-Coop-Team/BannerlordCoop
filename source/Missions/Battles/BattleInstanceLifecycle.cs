using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.ObjectManager;
using Missions.Agents;
using Missions.Messages;
using Missions.Services.Network;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>
/// The battle's P2P instance lifecycle. On entering the battle (<see cref="PlayerEnteredBattle"/>) it
/// connects this client to the mission-scoped mesh instance keyed by the map event's object-manager id —
/// identical on every client in the battle, so the server creates the instance on the first NAT punch and no
/// assignment round-trip is needed — and announces the entry over the relay. On mission end it announces the
/// departure and stops the mesh socket.
/// </summary>
public interface IBattleInstanceLifecycle : IDisposable
{
    /// <summary>
    /// Tear the instance down on mission end: optionally announce an unresolved battle retreat, end the spawn gate, clear this battle's troop suppliers,
    /// announce MissionLeft over the relay, stop the mesh socket, and clear the battle agent registry and
    /// local mission-membership mirror so stale mission state cannot survive into a later re-entry.
    /// </summary>
    void Leave(bool wasRetreat);

    /// <summary>Retain a routed survivor on its supplier before it leaves the agent registry.</summary>
    void RecordOwnedRout(Agent agent);
    void RecordPuppetRout(Agent agent);

    /// <summary>Retain holder health before withdrawal, including the successor's observed copy.</summary>
    void RecordWithdrawnHealth(Agent agent);
}

/// <inheritdoc cref="IBattleInstanceLifecycle"/>
public class BattleInstanceLifecycle : IBattleInstanceLifecycle
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleInstanceLifecycle>();

    private readonly IBattleNetwork network;
    private readonly INetwork relayNetwork;
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly ICoopMissionComponent coopMissionComponent;
    private readonly INetworkWorldItemRegistry worldItemRegistry;
    private readonly IBattleSession session;
    private readonly IMissionContext missionContext;
    private readonly IArmyMembership armyMembership;
    private readonly Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers;
    private bool healthReported;
    private readonly Dictionary<string, Dictionary<int, float>> healthByParty = new();
    private readonly Dictionary<string, Dictionary<int, float>> routedByParty = new();
    private readonly Dictionary<string, Dictionary<int, float>> withdrawnByParty = new();

    public BattleInstanceLifecycle(
        IBattleNetwork network,
        INetwork relayNetwork,
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        ICoopMissionComponent coopMissionComponent,
        INetworkWorldItemRegistry worldItemRegistry,
        IBattleSession session,
        IMissionContext missionContext,
        IArmyMembership armyMembership,
        Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers)
    {
        this.network = network;
        this.relayNetwork = relayNetwork;
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.coopMissionComponent = coopMissionComponent;
        this.worldItemRegistry = worldItemRegistry;
        this.session = session;
        this.missionContext = missionContext;
        this.armyMembership = armyMembership;
        this.suppliers = suppliers;

        messageBroker.Subscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Subscribe<NetworkMissionLeft>(Handle_LeaveMission);
        messageBroker.Subscribe<NetworkRequestBattleTroopHealth>(Handle_HealthRequest);
        messageBroker.Subscribe<NetworkBattleTroopHealthCollected>(Handle_HealthCollected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerEnteredBattle>(Handle_PlayerEnteredBattle);
        messageBroker.Unsubscribe<NetworkMissionLeft>(Handle_LeaveMission);
        messageBroker.Unsubscribe<NetworkRequestBattleTroopHealth>(Handle_HealthRequest);
        messageBroker.Unsubscribe<NetworkBattleTroopHealthCollected>(Handle_HealthCollected);
    }

    // The battle mission was opened locally and the controller attached by BattleMissionEntryPatch before the
    // event was published, so this is the live, mission-scoped owner of the P2P connection.
    // The spawn gate is engaged earlier, in BattleMissionEntryPatch's prefix (before the mission's troops
    // spawn). This handler only owns the P2P instance connect; BattleHostHandler requests the entry reserves
    // here and the host election later, at mission-ready (CoopBattleController.AfterStart).
    private void Handle_PlayerEnteredBattle(MessagePayload<PlayerEnteredBattle> payload)
    {
        var mapEvent = payload.What.MapEvent;
        if (mapEvent == null)
        {
            Logger.Warning("[BattleSync] PlayerEnteredBattle with no map event — skipping instance request");
            return;
        }

        if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId) == false)
        {
            Logger.Warning("[BattleSync] Could not resolve map event id — skipping instance request");
            return;
        }

        // OpenBattleMission can fire more than once around an encounter; connect once per mission.
        if (!session.TryBegin(mapEventId)) return;

        Logger.Information("[BattleSync] Requesting P2P battle instance mapEvent={MapEventId}", mapEventId);

        worldItemRegistry.Clear();
        network.Start();
        network.ConnectToInstance(mapEventId);
        coopMissionComponent.AgentRegistry.Clear();

        relayNetwork.SendAll(new NetworkMissionEntered(session.OwnControllerId, mapEventId, missionContext.Generation));
        Logger.Information("[Relay] Announced MissionEntered for battle instance {Instance}", mapEventId);
    }

    public void Leave(bool wasRetreat)
    {
        ReportFinalHealth();
        BattleSpawnGate.EndBattle();

        if (session.HasInstance)
        {
            if (wasRetreat
#if DEBUG
                && !session.DebugWithholdCompletion
#endif
                )
            {
                relayNetwork.SendAll(new NetworkBattleRetreated(session.InstanceId));
                Logger.Information("[Relay] Announced battle retreat for instance {Instance}", session.InstanceId);
            }
            CoopTroopSupplierRegistry.ClearBattle(session.InstanceId);
#if DEBUG
            // Retain server membership for the deadline fixture even if the local mission closes.
            if (!session.DebugWithholdCompletion)
#endif
            {
                relayNetwork.SendAll(new NetworkMissionLeft(session.OwnControllerId, session.InstanceId));
                Logger.Information("[Relay] Announced MissionLeft for battle instance {Instance}", session.InstanceId);
            }
        }

        network.Stop();
        coopMissionComponent.AgentRegistry.Clear();
        worldItemRegistry.Clear();

        // Wipe the local membership mirror on our way out. Stopping the socket clears only the direct peer
        // mappings; the server-announced membership set (which the absent-controller sweep consults) would
        // otherwise persist, and once we have left the server no longer fans this instance's churn to us — so
        // a controller that drops while we are away would keep looking present. On re-entry (BR-054) the
        // server re-announces the current members, so the mirror is rebuilt fresh.
        missionContext.EndInstance();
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
        if (!healthByParty.TryGetValue(origin.MapEventPartyId, out var survivors))
            healthByParty[origin.MapEventPartyId] = survivors = new Dictionary<int, float>();
        survivors[origin.UniqueSeed] = health;
        if (!routedByParty.TryGetValue(origin.MapEventPartyId, out var routed))
            routedByParty[origin.MapEventPartyId] = routed = new Dictionary<int, float>();
        routed[origin.UniqueSeed] = health;
    }

    public void RecordWithdrawnHealth(Agent agent)
    {
        if (healthReported || agent?.Origin is not CoopAgentOrigin origin || origin.MapEventPartyId == null
            || !agent.IsActive() || !(agent.Health > 0f)
            || !coopMissionComponent.AgentRegistry.TryGetAgentInfo(agent, out var info)
            || (info.CurrentAuthority != session.HostControllerId && !armyMembership.IsArmyParty(origin.MapEventPartyId))) return;
        // A successor needs its last observed holder health if that holder drops before replying.
        if (!withdrawnByParty.TryGetValue(origin.MapEventPartyId, out var survivors))
            withdrawnByParty[origin.MapEventPartyId] = survivors = new Dictionary<int, float>();
        survivors[origin.UniqueSeed] = agent.Health;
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
            {
                if (string.IsNullOrEmpty(partyId)) continue;
                var routed = routedByParty.TryGetValue(partyId, out var saved)
                    ? new Dictionary<int, float>(saved) : new Dictionary<int, float>();
                if (withdrawnByParty.TryGetValue(partyId, out var withdrawn))
                    foreach (var value in withdrawn) routed[value.Key] = value.Value;
                var survivors = new Dictionary<int, float>(routed);
                // After a disconnect the host can supply an army party another captain still commands.
                var registry = coopMissionComponent.AgentRegistry;
                var agents = armyMembership.IsArmyParty(partyId)
                    ? registry.GetControllerIds().SelectMany(registry.GetAgents)
                    : registry.GetAgents(session.OwnControllerId);
                foreach (var info in agents)
                {
                    var agent = info.Agent;
                    if (agent?.Origin is CoopAgentOrigin origin && origin.MapEventPartyId == partyId
                        && agent.IsActive() && agent.Health > 0f)
                        survivors[origin.UniqueSeed] = agent.Health;
                }
                relayNetwork.SendAll(new NetworkBattleTroopHealth(session.InstanceId, partyId,
                    survivors, 0, routed, request.SnapshotId));
                ForgetWithdrawnHealth(partyId);
            }
        }, context: nameof(Handle_HealthRequest));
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

    private void ReportFinalHealth()
    {
        if (healthReported || !session.HasInstance) return;
        healthReported = true;
        var suppliedByParty = new Dictionary<string, int>();
        var currentSuppliers = suppliers(session.InstanceId);
        foreach (var supplier in currentSuppliers)
            foreach (var (partyId, supplied) in supplier.GetSuppliedByParty())
            {
                if (!healthByParty.ContainsKey(partyId))
                    healthByParty[partyId] = new Dictionary<int, float>();
                suppliedByParty[partyId] = supplied;
            }

        if (session.IsLocalHost)
            foreach (var party in withdrawnByParty)
            {
                if (!healthByParty.TryGetValue(party.Key, out var survivors))
                    healthByParty[party.Key] = survivors = new Dictionary<int, float>();
                if (!routedByParty.TryGetValue(party.Key, out var routed))
                    routedByParty[party.Key] = routed = new Dictionary<int, float>();
                foreach (var value in party.Value)
                    survivors[value.Key] = routed[value.Key] = value.Value;
            }

        var registry = coopMissionComponent.AgentRegistry;
        foreach (var controllerId in registry.GetControllerIds())
            foreach (var info in registry.GetAgents(controllerId))
            {
                var agent = info.Agent;
                if (agent?.Origin is not CoopAgentOrigin origin) continue;
                bool ownsHealth = info.CurrentAuthority == session.OwnControllerId;
                // Seal puppet callbacks too, before registry teardown removes the authority probe.
                origin.OnMissionEnded(agent.Health, ownsHealth);
                if (!agent.IsActive() || !(agent.Health > 0f) || origin.MapEventPartyId == null) continue;
                if (!ReportsHealth(origin.MapEventPartyId, ownsHealth, currentSuppliers)) continue;
                if (!healthByParty.TryGetValue(origin.MapEventPartyId, out var survivors))
                    healthByParty[origin.MapEventPartyId] = survivors = new Dictionary<int, float>();
                survivors[origin.UniqueSeed] = agent.Health;
            }

        foreach (var party in healthByParty)
            relayNetwork.SendAll(new NetworkBattleTroopHealth(session.InstanceId, party.Key, party.Value,
                suppliedByParty.TryGetValue(party.Key, out var supplied) ? supplied : 0,
                routedByParty.TryGetValue(party.Key, out var routed) ? routed : null));
    }

    private void Handle_LeaveMission(MessagePayload<NetworkMissionLeft> payload)
    {
        // Our own broadcast echoed back by a peer — ignore. Later phases despawn the leaver's troops here
        // (see CoopLocationsController.Handle_LeaveMission); the retreat/adoption paths already cover troops.
        if (session.IsOwn(payload.What.ControllerId)) return;

        Logger.Information("[BattleSync] Peer {ControllerId} left battle instance {Instance}", payload.What.ControllerId, session.InstanceId);
    }
}
