using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Distinguishes any participating army from the local player's own deployment group.</summary>
public interface IArmyMembership
{
    bool IsArmyAgent(Agent agent);
    bool IsArmyParty(string partyId);
    bool IsOwnArmyParty(string partyId);
    bool IsOwnArmyAgent(Agent agent);
}

/// <summary>Publishes private previews and tracks their deferred registrations.</summary>
public interface IArmyRoster : IArmyMembership
{
    bool RevealHostTroops { get; }
    bool IsDeparted(string controllerId);
    void WaitForPuppet(Guid id, string controllerId);
    void PublishInitial(Func<string, List<BattleAgentSpawnData>> buildRecords, bool committed);
    void PublishToJoiner(Func<string, List<BattleAgentSpawnData>> buildRecords, string joining);
}

/// <summary>The private spawn barrier and the party grants used to verify a survivor's initial layout.</summary>
public sealed class ArmyRoster : IArmyRoster, IDisposable
{
    internal enum Departure { Replayed, Withdrawn, Disconnected }

    private const float SpawnTimeoutSeconds = 15f;
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyRoster>();
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IBattleAgentSpawnBatchCodec codec;
    private readonly IArmyReserves reserves;
    private readonly Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers;
    private readonly Action endMission;
    private readonly IHostEpochPolicy epochs;
    private readonly HashSet<string> waitingFor = new();
    private readonly Dictionary<Guid, string> pendingAgents = new();
    private readonly Dictionary<string, NetworkArmyRecoveryRoster> recoveryRosters = new();
    private readonly Dictionary<string, Departure> departed = new();
    private float pendingSeconds;
    private bool disposed;
    private bool recoveryChanged;
    private NetworkRequestInitialArmyLayout initialRequest;
    private bool previewsComplete;

    public BattleArmy[] Armies { get; private set; } = Array.Empty<BattleArmy>();
    public BattleArmy Army { get; private set; }
    public bool IsReady => waitingFor.Count == 0 && pendingAgents.Count == 0;
    public bool InitialSent { get; private set; }
    public event Action InitialSpawnsSent;
    private bool RecoveringInitial => Army != null && IsDeparted(Army.LeaderId) && !previewsComplete;
    public IEnumerable<string> Departed => departed.Keys;

    // A host outside the army has no deployment puppets. One surviving member reveals its orphans.
    public bool RevealHostTroops => Army != null && !Army.Controllers.Contains(session.HostControllerId)
        && session.IsOwn(FirstSurvivor(Army));

    public ArmyRoster(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IBattleAgentSpawnBatchCodec codec, IArmyReserves reserves,
        IHostEpochPolicy epochs, Func<string, IReadOnlyList<CoopTroopSupplier>> suppliers, Action endMission)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.codec = codec;
        this.reserves = reserves;
        this.suppliers = suppliers;
        this.endMission = endMission;
        this.epochs = epochs;
    }

    public void Enter(BattleArmy[] armies)
    {
        Armies = armies;
        Army = armies.FirstOrDefault(a => a.Controllers.Contains(session.OwnControllerId));
        if (Army == null) return;
        foreach (var id in Army.Controllers)
            if (!session.IsOwn(id)) waitingFor.Add(id);
        broker.Subscribe<NetworkRequestInitialArmyLayout>(Handle_RequestInitial);
        broker.Subscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Subscribe<NetworkArmyRecoveryRoster>(Handle_RecoveryRoster);
    }

    public void Dispose()
    {
        disposed = true;
        if (Army == null) return;
        broker.Unsubscribe<NetworkRequestInitialArmyLayout>(Handle_RequestInitial);
        broker.Unsubscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Unsubscribe<NetworkArmyRecoveryRoster>(Handle_RecoveryRoster);
    }

    public bool IsArmyParty(string partyId) => Armies.Any(a => a.MapEventPartyIds.Contains(partyId));

    public bool IsOwnArmyParty(string partyId) => Army != null && Army.MapEventPartyIds.Contains(partyId);

    public bool IsOwnArmyAgent(Agent agent) => Army != null && Army.Contains(agent);

    public BattleArmy FindArmy(Agent agent)
    {
        foreach (var army in Armies)
            if (army.Contains(agent)) return army;
        return null;
    }

    public bool IsArmyAgent(Agent agent) => FindArmy(agent.IsMount ? agent.RiderAgent : agent) != null;

    public bool IsDeparted(string controllerId) => departed.ContainsKey(controllerId);

    public bool IsDisconnected(string controllerId) =>
        departed.TryGetValue(controllerId, out var reason) && reason == Departure.Disconnected;

    public string FirstSurvivor(BattleArmy army) => army.Controllers.FirstOrDefault(id => !IsDeparted(id));

    internal bool Depart(string controllerId, Departure reason)
    {
        if (!Armies.Any(a => a.Controllers.Contains(controllerId))) return false;
        if (departed.TryGetValue(controllerId, out var previous))
        {
            // A plan can report an absence before the server confirms the disconnect.
            if (previous != Departure.Replayed || reason != Departure.Disconnected) return false;
            departed[controllerId] = reason;
            return true;
        }
        departed.Add(controllerId, reason);
        waitingFor.Remove(controllerId);
        if (reason == Departure.Withdrawn)
            foreach (var id in pendingAgents.Where(p => p.Value == controllerId).Select(p => p.Key).ToArray())
                pendingAgents.Remove(id);
        if (Army?.Controllers.Contains(controllerId) == true)
        {
            recoveryRosters.Remove(controllerId);
            recoveryRosters.Remove(session.OwnControllerId);
        }
        return true;
    }

    internal void Return(string controllerId)
    {
        departed.Remove(controllerId);
        if (Army?.LeaderId == controllerId) initialRequest = null;
        if (Army?.Controllers.Contains(controllerId) == true) recoveryRosters.Remove(session.OwnControllerId);
    }

    public void PublishInitial(Func<string, List<BattleAgentSpawnData>> buildRecords, bool committed)
    {
        if (Armies.Length == 0) return;
        if (!InitialSent)
        {
            if (Army != null && !committed) SendRoster(buildRecords, Army.Controllers);
            // Outside hosts must send public spawn batches before granting the absent party.
            InitialSent = true;
            InitialSpawnsSent?.Invoke();
        }
        if (!committed && RecoveringInitial && IsReady && !recoveryRosters.ContainsKey(session.OwnControllerId))
            SendRecoveryRoster(buildRecords, Army.Controllers);
    }

    public void PublishToJoiner(Func<string, List<BattleAgentSpawnData>> buildRecords, string joining)
    {
        if (!InitialSent || Army == null || !Army.Controllers.Contains(joining)) return;
        var recipients = new[] { joining };
        SendRoster(buildRecords, recipients);
        if (RecoveringInitial && IsReady) SendRecoveryRoster(buildRecords, recipients);
    }

    private void SendRoster(Func<string, List<BattleAgentSpawnData>> buildRecords, string[] recipients)
    {
        var records = buildRecords(session.OwnControllerId);
        var parties = GetGrants(Army, includeSupplied: false);
        reserves.Register(parties);
        var preview = new NetworkArmyRoster(session.InstanceId, session.OwnControllerId,
            records.Select(r => r.AgentId).ToArray(), parties);
        SendBatches(records, recipients, preview);
    }

    private void SendRecoveryRoster(Func<string, List<BattleAgentSpawnData>> buildRecords, string[] recipients)
    {
        var records = buildRecords(session.OwnControllerId);
        // A late loader may never have seen the departed leader's last batch. Replay adopted copies privately.
        foreach (var holder in registry.GetControllerIds())
        {
            if (session.IsOwn(holder) || (!session.IsHostController(holder) && !IsDeparted(holder))) continue;
            records.AddRange(buildRecords(holder).Where(r => IsDeparted(r.OriginalOwnerControllerId)
                || !Army.Controllers.Contains(holder)));
        }
        var survivors = Army.Controllers.Where(id => !IsDeparted(id)).ToArray();
        var replay = new NetworkArmyRecoveryRoster(session.InstanceId, session.OwnControllerId,
            records.Select(r => r.AgentId).ToArray(), GetGrants(Army, includeSupplied: true), survivors);
        RecordRecovery(replay);
        SendBatches(records, recipients, replay);
    }

    private void SendBatches(List<BattleAgentSpawnData> records, string[] recipients, IMessage marker)
    {
        var batches = codec.Encode(records, SpawnBatchPurpose.Initial);
        foreach (var id in recipients)
        {
            if (session.IsOwn(id)) continue;
            foreach (var batch in batches) network.Send(id, batch);
            network.Send(id, marker);
        }
    }

    public PartyReserve[] GetGrants(BattleArmy army, bool includeSupplied) =>
        suppliers(session.InstanceId).SelectMany(s => s.GetArmyReserves(army.MapEventPartyIds, includeSupplied)).ToArray();

    public void RestoreSupply(NetworkRestoreArmySupply supply)
    {
        reserves.Register(supply.HostGrants);
        foreach (var supplier in suppliers(session.InstanceId))
        {
            if (!InitialSent) supplier.RestoreLostPreviews(supply.LostPreviews ?? Array.Empty<string>());
            else reserves.Register(supplier.GetArmyReserves(Army.MapEventPartyIds).ToArray());
        }
    }

    private void Handle_Roster(MessagePayload<NetworkArmyRoster> payload)
    {
        GameThread.RunSafe(() =>
        {
            var roster = payload.What;
            if (disposed || roster.InstanceId != session.InstanceId || !waitingFor.Remove(roster.ControllerId)) return;
            reserves.Register(roster.Reserves);
            ExpectAgents(roster.Agents, roster.ControllerId);
        }, context: nameof(Handle_Roster));
    }

    private void Handle_RecoveryRoster(MessagePayload<NetworkArmyRecoveryRoster> payload)
    {
        GameThread.RunSafe(() =>
        {
            var roster = payload.What;
            if (disposed || previewsComplete || roster.InstanceId != session.InstanceId || IsDeparted(roster.ControllerId)) return;
            RecordRecovery(roster);
            ExpectAgents(roster.Agents, roster.ControllerId);
        }, context: nameof(Handle_RecoveryRoster));
    }

    private void RecordRecovery(NetworkArmyRecoveryRoster roster)
    {
        recoveryRosters[roster.ControllerId] = roster;
        recoveryChanged = true;
    }

    private void Handle_RequestInitial(MessagePayload<NetworkRequestInitialArmyLayout> payload) =>
        GameThread.RunSafe(() => RequestInitial(payload.What), context: nameof(Handle_RequestInitial));

    public void RequestInitial(NetworkRequestInitialArmyLayout request)
    {
        if (disposed || previewsComplete || request.InstanceId != session.InstanceId) return;
        if (epochs.IsStale(request.HostEpoch, session.HostEpoch)) return;
        initialRequest = request;
        recoveryChanged = true;
    }

    public NetworkRequestInitialArmyLayout TakeReadyRequest()
    {
        if (!recoveryChanged || initialRequest?.HostEpoch != session.HostEpoch) return null;
        if (!RecoveringInitial || !IsReady) return null;
        recoveryChanged = false;
        var survivors = Army.Controllers.Where(id => !IsDeparted(id)).ToArray();
        if (survivors.Any(id => !recoveryRosters.TryGetValue(id, out var roster)
            || roster.Survivors == null || !survivors.SequenceEqual(roster.Survivors))) return null;
        return initialRequest;
    }

    public bool PrepareInitial(ArmyFormation[] formations)
    {
        var result = reserves.PrepareInitial(Army.MapEventPartyIds, recoveryRosters.Values, initialRequest.HostGrants, formations);
        if (result == ArmyRosterResult.WaitingForGrant)
        {
            Logger.Debug("Waiting for regranted parties for army {Leader}", Army.LeaderId);
            return false;
        }
        initialRequest = null;
        return CheckInitial(result);
    }

    public bool CheckInitial(ArmyRosterResult result)
    {
        if (result == ArmyRosterResult.Valid) return true;
        Logger.Error("Invalid initial deployment for army {Leader}: {Failure}", Army.LeaderId, result);
        FailDeployment();
        return false;
    }

    public void ReceivePlan(NetworkArmyPlan plan)
    {
        previewsComplete = true;
        initialRequest = null;
        recoveryRosters.Clear();
        if (plan.Phase == ArmyPlanPhase.Initial)
        {
            foreach (var slot in plan.Layout.Formations ?? Array.Empty<ArmyFormation>())
                ExpectAgents(slot.Agents, plan.LeaderId);
        }
        if (plan.Phase == ArmyPlanPhase.Active)
        {
            // Rejoin uses catch-up batches from current simulators, not the pre-battle roster.
            waitingFor.Clear();
            pendingAgents.Clear();
        }
    }

    // Reliable delivery orders messages, but team setup and the render budget can defer registration.
    private void ExpectAgents(Guid[] agents, string controller)
    {
        foreach (var id in agents ?? Array.Empty<Guid>())
            if (!registry.TryGetAgentInfo(id, out _)) WaitForPuppet(id, controller);
    }

    public void WaitForPuppet(Guid id, string controllerId)
    {
        if (pendingAgents.Count == 0) pendingSeconds = 0;
        pendingAgents[id] = controllerId;
    }

    public void RegisterPuppet(Guid id)
    {
        pendingAgents.Remove(id);
        recoveryChanged = true;
        if (RecoveringInitial && registry.TryGetAgentInfo(id, out var info)
            && !Army.Controllers.Contains(info.OriginalOwner))
            recoveryRosters.Remove(session.OwnControllerId);
    }

    public bool CheckPuppetTimeout(float dt)
    {
        // A peer still loading is never a local spawn failure.
        if (waitingFor.Count != 0 || pendingAgents.Count == 0)
        {
            pendingSeconds = 0;
            return false;
        }
        pendingSeconds += dt;
        if (pendingSeconds < SpawnTimeoutSeconds) return false;
        Logger.Error("Could not field army agents {Agents}", pendingAgents.Keys);
        FailDeployment();
        return true;
    }

    public void FailDeployment()
    {
        pendingAgents.Clear();
        endMission();
    }
}
