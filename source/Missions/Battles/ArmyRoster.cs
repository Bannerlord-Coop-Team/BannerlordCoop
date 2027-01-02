using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using Missions.Services.Network;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Battles;

/// <summary>Publishes private previews and tracks their deferred registrations.</summary>
public interface IArmyRoster : IDisposable
{
    bool RevealHostTroops { get; }
    bool IsReady { get; }
    bool InitialSent { get; }
    bool PreviewSent { get; }
    event Action InitialSpawnsSent;
    void Enter(BattleArmy[] armies);
    bool Depart(string controllerId, ArmyDeparture reason);
    void Return(string controllerId);
    void ReceivePlan(NetworkArmyPlan plan);
    void RegisterPuppet(Guid id);
    bool CheckPuppetTimeout(float dt);
    void WaitForPuppet(Guid id, string controllerId);
    PartyReserve[] RegisterReserves();
    void PublishInitial(Func<string, List<BattleAgentSpawnData>> buildRecords, bool committed);
    void PublishToJoiner(Func<string, List<BattleAgentSpawnData>> buildRecords, string joining);
}

/// <summary>Tracks private roster previews and the agents still waiting for registration.</summary>
public sealed class ArmyRoster : IArmyRoster
{
    private const float SpawnTimeoutSeconds = 15f;
    private static readonly ILogger Logger = LogManager.GetLogger<ArmyRoster>();
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly IArmyRosterMembers members;
    private readonly INetworkAgentRegistry registry;
    private readonly IBattleAgentSpawnBatchCodec codec;
    private readonly IArmyReserves reserves;
    private readonly Action endMission;
    private readonly IArmyRecovery recovery;
    private readonly IArmySupply supply;
    private readonly IMissionContext missionContext;
    private readonly HashSet<string> waitingFor = new();
    private readonly Dictionary<Guid, string> pendingAgents = new();
    private float pendingSeconds;
    private bool battleStarted;
    private bool disposed;

    private BattleArmy Army => members.Army;
    public bool IsReady => waitingFor.Count == 0 && pendingAgents.Count == 0;
    public bool InitialSent { get; private set; }
    public bool PreviewSent { get; private set; }
    public event Action InitialSpawnsSent;
    // A host outside the army has no deployment puppets. One surviving member reveals its orphans.
    public bool RevealHostTroops => Army != null && OutsideHost != null && session.IsOwn(members.FirstSurvivor(Army));

    public ArmyRoster(IBattleNetwork network, IMessageBroker broker, IBattleSession session, IArmyRosterMembers members,
        INetworkAgentRegistry registry, IBattleAgentSpawnBatchCodec codec, IArmyReserves reserves,
        IArmyRecovery recovery, IArmySupply supply, IMissionContext missionContext, Action endMission)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.members = members;
        this.registry = registry;
        this.codec = codec;
        this.reserves = reserves;
        this.recovery = recovery;
        this.supply = supply;
        this.missionContext = missionContext;
        this.endMission = endMission;
    }

    public void Enter(BattleArmy[] armies)
    {
        members.Enter(armies);
        if (Army == null) return;
        foreach (var id in Army.Controllers)
            if (!session.IsOwn(id)) waitingFor.Add(id);
        broker.Subscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Subscribe<NetworkArmyRecoveryRoster>(Handle_RecoveryRoster);
    }

    public void Dispose()
    {
        disposed = true;
        if (Army == null) return;
        broker.Unsubscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Unsubscribe<NetworkArmyRecoveryRoster>(Handle_RecoveryRoster);
    }

    public bool Depart(string controllerId, ArmyDeparture reason)
    {
        // The campaign may already have announced a return since the host sent this snapshot.
        if (reason == ArmyDeparture.Replayed && missionContext.ControllersInMission.Contains(controllerId)) return false;
        if (!members.Depart(controllerId, reason)) return false;
        waitingFor.Remove(controllerId);
        if (reason == ArmyDeparture.Withdrawn)
            foreach (var id in pendingAgents.Where(p => p.Value == controllerId).Select(p => p.Key).ToArray())
                pendingAgents.Remove(id);
        if (Army?.Controllers.Contains(controllerId) == true) recovery.Invalidate(controllerId);
        return true;
    }

    public void Return(string controllerId)
    {
        members.Return(controllerId);
        if (Army?.Controllers.Contains(controllerId) == true) recovery.Invalidate(controllerId);
    }

    public void PublishInitial(Func<string, List<BattleAgentSpawnData>> buildRecords, bool committed)
    {
        if (members.Armies.Length == 0) return;
        if (!InitialSent)
        {
            PreviewSent = Army != null && !committed && !battleStarted;
            if (PreviewSent) SendRoster(buildRecords, Army.Controllers);
            // Outside hosts must send public spawn batches before granting the absent party.
            InitialSent = true;
            InitialSpawnsSent?.Invoke();
        }
        if (!committed && recovery.NeedsReplay && IsReady && !recovery.OwnReplaySent)
            SendRecoveryRoster(buildRecords, Army.Controllers);
    }

    public void PublishToJoiner(Func<string, List<BattleAgentSpawnData>> buildRecords, string joining)
    {
        if (!InitialSent || battleStarted || Army == null || !Army.Controllers.Contains(joining)) return;
        var recipients = new[] { joining };
        // A host outside the army has no private previews to send. Every loaded member replays the orphans it simulates,
        // and the joiner skips the copies it already has.
        SendRoster(buildRecords, recipients, OutsideHost);
        if (recovery.NeedsReplay && IsReady) SendRecoveryRoster(buildRecords, recipients);
    }

    private string OutsideHost => Army.Controllers.Contains(session.HostControllerId) ? null : session.HostControllerId;

    private void SendRoster(Func<string, List<BattleAgentSpawnData>> buildRecords, string[] recipients, string orphanHolder = null)
    {
        var records = buildRecords(session.OwnControllerId);
        if (orphanHolder != null) records.AddRange(buildRecords(orphanHolder));
        var parties = RegisterReserves();
        var preview = new NetworkArmyRoster(session.InstanceId, session.OwnControllerId,
            records.Select(r => r.AgentId).ToArray(), parties);
        SendBatches(records, recipients, preview);
    }

    public PartyReserve[] RegisterReserves()
    {
        var parties = supply.GetGrants(Army).Select(p => p.Remaining()).ToArray();
        reserves.Register(parties);
        return parties;
    }

    private void SendRecoveryRoster(Func<string, List<BattleAgentSpawnData>> buildRecords, string[] recipients)
    {
        var records = buildRecords(session.OwnControllerId);
        // A late loader may never have seen the departed leader's last batch. Replay adopted copies privately.
        foreach (var holder in registry.GetControllerIds())
        {
            bool mayHoldAdopted = session.IsHostController(holder) || members.IsDeparted(holder);
            if (session.IsOwn(holder) || !mayHoldAdopted) continue;
            bool outsideHolder = !Army.Controllers.Contains(holder);
            records.AddRange(buildRecords(holder).Where(r => outsideHolder || members.IsDeparted(r.OriginalOwnerControllerId)));
        }
        var survivors = members.Survivors(Army);
        var replay = new NetworkArmyRecoveryRoster(session.InstanceId, session.OwnControllerId,
            records.Select(r => r.AgentId).ToArray(), supply.GetGrants(Army), survivors);
        recovery.RecordRecovery(replay);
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
            if (disposed || recovery.Complete || roster.InstanceId != session.InstanceId || members.IsDeparted(roster.ControllerId)) return;
            recovery.RecordRecovery(roster);
            ExpectAgents(roster.Agents, roster.ControllerId);
        }, context: nameof(Handle_RecoveryRoster));
    }

    public void ReceivePlan(NetworkArmyPlan plan)
    {
        if (plan.Phase == ArmyPlanPhase.Recovering)
        {
            foreach (var slot in plan.Layout.Formations ?? Array.Empty<ArmyFormation>())
                ExpectAgents(slot.Agents, plan.LeaderId);
        }
        if (plan.Phase == ArmyPlanPhase.Active)
        {
            // Rejoin uses catch-up batches from current simulators, not the pre-battle roster.
            battleStarted = true;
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
        if (recovery.NeedsReplay && registry.TryGetAgentInfo(id, out var info)
            && !Army.Controllers.Contains(info.OriginalOwner))
            recovery.Invalidate(session.OwnControllerId);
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
        endMission();
        return true;
    }
}
