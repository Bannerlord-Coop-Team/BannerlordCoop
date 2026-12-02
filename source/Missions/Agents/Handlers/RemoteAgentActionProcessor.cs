using Common;
using Common.Logging;
using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using Missions.Agents.Packets;
using Missions.Battles;
#if DEBUG
using Missions.Diagnostics;
#endif
using Missions.Messages;
using Missions.Services.Network;
using Serilog;
using System;
using System.Collections.Generic;
using System.Threading;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public interface IRemoteAgentActionProcessor : IDisposable
{
    void BindPilotSeats(string battleId, ISiegeMachineStateReplicator machineState);
    AgentPilotSeatData? CapturePilotSeat(CoopAgentInfo info, AgentPilotSeatData? previous);
    int GetOutgoingBattleHostEpoch();
    void ClearTransferredAgentStates();
    void ApplyRemoteGuardStates();
    void RefreshRemoteGuardStatesAfterMovement();
    void AdvanceRemoteGuardStatesAfterNativeTick();
    void Receive(AgentActionPacket packet);
    void HandleBattleHostAssigned(NetworkBattleHostAssigned message);
}

public partial class RemoteAgentActionProcessor : IRemoteAgentActionProcessor
{
    private const float RetainedGuardReleaseBlendPeriod = 0.4f;
    private const int MaxFootReleaseAttempts = 3;
    private static readonly ILogger Logger = LogManager.GetLogger<RemoteAgentActionProcessor>();

    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IBattleHostRegistry battleHostRegistry;
    private readonly IMissionContext missionContext;
    private readonly IAgentVisualActionAccessor agentVisualActionAccessor;

    // All receive-side state for one agent stays together so authority changes clear it atomically.
    private readonly Dictionary<Guid, RemoteAgentActionState> _agentStates =
        new Dictionary<Guid, RemoteAgentActionState>();
    // These indexes keep the per-tick paths scoped to agents that currently need work.
    private readonly HashSet<Guid> _pendingActionAgentIds = new HashSet<Guid>();
    private readonly HashSet<Guid> _retainedGuardAgentIds = new HashSet<Guid>();
    private readonly HashSet<Guid> _pendingFootReleaseAgentIds = new HashSet<Guid>();
    private readonly Queue<CoopAgentInfo> _localAuthorityChanges = new Queue<CoopAgentInfo>();
    private readonly Dictionary<int, MigrationLineage> _migrationLineages =
        new Dictionary<int, MigrationLineage>();
    private readonly HashSet<string> _knownBattleHostControllers =
        new HashSet<string>();
    private readonly object _knownBattleHostControllersGate = new object();

    private int _appliedMigrationEpoch;
    private int _highestReceivedHostActionEpoch;
    private bool _disposed;

    private sealed class RemoteAgentActionState
    {
        public RemoteGuardState RetainedGuard;
        public ActionOverride Channel0Override;
        public ActionOverride Channel1Override;
        public RemoteActionSequence? LastSequence;
        public Dictionary<string, RemoteAction> PendingByController;
        public MigratedActionAuthority? MigratedAuthority;
        public Dictionary<(string ControllerId, bool IsBattleHost), EquipmentBaseline> EquipmentByAuthority;
        public PilotSeatAttachment PilotSeat;
        public RemoteAction? PendingPilotSeat;

        public void ObserveAppliedAction(int channel, int actionIndex)
        {
            ref ActionOverride action = ref (channel == 0 ? ref Channel0Override : ref Channel1Override);
            action.RecordAppliedAction(actionIndex);
        }

        public bool IsEmpty =>
            RetainedGuard == null
            && PilotSeat == null
            && !PendingPilotSeat.HasValue
            && !LastSequence.HasValue
            && (PendingByController == null || PendingByController.Count == 0)
            && !MigratedAuthority.HasValue
            && (EquipmentByAuthority == null || EquipmentByAuthority.Count == 0);
    }

    internal struct ActionOverride
    {
        private int releaseAttemptsRemaining;
        public int? Index { get; private set; }
        public bool IsReleasePending => releaseAttemptsRemaining > 0;
        public bool UseGuardReleaseBlend { get; set; }

        public void RecordAppliedAction(int actionIndex)
        {
            Index = actionIndex >= 0 ? actionIndex : (int?)null;
            CancelRelease();
        }

        public bool ObserveSnapshot(bool hasExplicitAction)
        {
            if (hasExplicitAction)
            {
                CancelRelease();
                return false;
            }
            if (!Index.HasValue || IsReleasePending) return false;

            releaseAttemptsRemaining = MaxFootReleaseAttempts;
            return true;
        }

        public void CancelRelease()
        {
            releaseAttemptsRemaining = 0;
            UseGuardReleaseBlend = false;
        }

        public void ObserveRejectedRelease() => releaseAttemptsRemaining--;

        public void ForgetIfMatches(int releasedIndex)
        {
            if (Index == releasedIndex)
                this = default;
        }
    }

    private readonly struct EquipmentBaseline
    {
        public readonly int HostEpoch;
        public readonly long Revision;
        public readonly long AuthorityRevision;
        public readonly AgentEquipmentData Equipment;

        public EquipmentBaseline(int hostEpoch, long revision, AgentEquipmentData equipment, long authorityRevision)
        {
            HostEpoch = hostEpoch;
            Revision = revision;
            AuthorityRevision = authorityRevision;
            Equipment = equipment;
        }
    }

    private enum RemoteActionApplyResult
    {
        Applied,
        AgentNotReady,
        Stale,
        WrongAuthority
    }

    private enum MountedGuardRearmPhase
    {
        None,
        NeutralInput,
        NeutralInputObserved,
        DesiredInput
    }

    private enum RemoteGuardTickPhase
    {
        BeforeNativeTick,
        AfterMovement,
        AfterNativeTick
    }

    private sealed class RemoteGuardState
    {
        public readonly RemoteAction Action;
        public readonly int GuardActionChannel;
        public readonly ActionIndexCache GuardAction;
        public readonly bool DrivesMountedReactionPresentation;
        public bool HasGuardCommand;
        public MountedGuardRearmPhase MountedGuardRearm;
        public Agent.GuardMode LastCommandedGuardMode;
        public int LastCommandedMountIndex;

        public RemoteGuardState(
            RemoteAction action,
            int guardActionChannel,
            ActionIndexCache guardAction,
            RemoteGuardState previousGuard)
        {
            Action = action;
            GuardActionChannel = guardActionChannel;
            GuardAction = guardAction;
            DrivesMountedReactionPresentation =
                action.Data.IsPlayerControlled
                && action.Data.GuardActionIsReaction
                && GetMountedGuardPresentationChannel(action.Data) >= 0;
            HasGuardCommand = DrivesMountedReactionPresentation
                ? false
                : previousGuard?.HasGuardCommand ?? false;
            MountedGuardRearm = MountedGuardRearmPhase.None;
            LastCommandedGuardMode = previousGuard?.LastCommandedGuardMode
                ?? Agent.GuardMode.None;
            LastCommandedMountIndex = previousGuard?.LastCommandedMountIndex
                ?? -1;
        }

        public RemoteGuardState(
            RemoteAction action,
            RemoteGuardState retainedGuard)
        {
            Action = action;
            GuardActionChannel = retainedGuard.GuardActionChannel;
            GuardAction = retainedGuard.GuardAction;
            DrivesMountedReactionPresentation =
                action.Data.IsPlayerControlled
                && retainedGuard.DrivesMountedReactionPresentation;
            HasGuardCommand = retainedGuard.HasGuardCommand;
            MountedGuardRearm = retainedGuard.MountedGuardRearm;
            LastCommandedGuardMode = retainedGuard.LastCommandedGuardMode;
            LastCommandedMountIndex = retainedGuard.LastCommandedMountIndex;
        }
    }

    private readonly struct RemoteAction
    {
        public readonly string ControllerId;
        public readonly AgentActionData Data;
        public readonly long Sequence;
        public readonly int BattleHostEpoch;

        public RemoteAction(
            string controllerId,
            AgentActionData data,
            long sequence,
            int battleHostEpoch)
        {
            ControllerId = controllerId;
            Data = data;
            Sequence = sequence;
            BattleHostEpoch = battleHostEpoch;
        }
    }

    private readonly struct MigratedActionAuthority
    {
        public readonly string ObservedAuthority;
        public readonly long ObservedAuthorityRevision;
        public readonly string ControllerId;
        public readonly int BattleHostEpoch;

        public MigratedActionAuthority(
            string observedAuthority,
            long observedAuthorityRevision,
            string controllerId,
            int battleHostEpoch)
        {
            ObservedAuthority = observedAuthority;
            ObservedAuthorityRevision = observedAuthorityRevision;
            ControllerId = controllerId;
            BattleHostEpoch = battleHostEpoch;
        }
    }

    private readonly struct MigrationLineage
    {
        public readonly string HostControllerId;
        public readonly HashSet<string> SourceAuthorities;

        public MigrationLineage(
            string hostControllerId,
            HashSet<string> sourceAuthorities)
        {
            HostControllerId = hostControllerId;
            SourceAuthorities = sourceAuthorities;
        }
    }

    private readonly struct RemoteActionSequence
    {
        public readonly long AuthorityRevision;
        public readonly string ControllerId;
        public readonly long Sequence;
        public readonly int BattleHostEpoch;

        public RemoteActionSequence(
            string controllerId,
            long sequence,
            int battleHostEpoch,
            long authorityRevision)
        {
            AuthorityRevision = authorityRevision;
            ControllerId = controllerId;
            Sequence = sequence;
            BattleHostEpoch = battleHostEpoch;
        }
    }

    public RemoteAgentActionProcessor(
        INetworkAgentRegistry agentRegistry,
        IControllerIdProvider controllerIdProvider,
        IBattleHostRegistry battleHostRegistry,
        IMissionContext missionContext,
        IAgentVisualActionAccessor agentVisualActionAccessor)
    {
        this.agentRegistry = agentRegistry;
        this.controllerIdProvider = controllerIdProvider;
        this.battleHostRegistry = battleHostRegistry;
        this.missionContext = missionContext;
        this.agentVisualActionAccessor = agentVisualActionAccessor;

        agentRegistry.AgentBecameLocallyControlled += OnAgentBecameLocallyControlled;
        agentRegistry.AgentRemoved += OnAgentRemoved;
        agentRegistry.AgentsCleared += OnAgentsCleared;
    }

    public int GetOutgoingBattleHostEpoch()
    {
        string mapEventId = BattleSpawnGate.ActiveMapEventId;
        if (mapEventId == null
            || !battleHostRegistry.TryGet(mapEventId, out var assignment)
            || assignment.HostControllerId != controllerIdProvider.ControllerId)
        {
            return 0;
        }

        return assignment.Epoch;
    }

    private void OnAgentBecameLocallyControlled(CoopAgentInfo info) =>
        GameThread.RunSafe(() =>
        {
            if (_disposed || !_agentStates.TryGetValue(info.AgentId, out var state)
                || !agentRegistry.IsLocallyControlled(info.AgentId)) return;

            ClearPilotSeat(info.AgentId, state);
            // Keep the inherited guard through native collision and clear it at the next action poll.
            _localAuthorityChanges.Enqueue(info);
        });

    public void ClearTransferredAgentStates()
    {
        while (_localAuthorityChanges.Count > 0)
        {
            CoopAgentInfo info = _localAuthorityChanges.Dequeue();
            // A new local registration gets its own notification, so skip the replaced registration.
            if (agentRegistry.IsLocallyControlled(info.AgentId)
                && agentRegistry.TryGetAgentInfo(info.AgentId, out var registered)
                && ReferenceEquals(info, registered))
            {
                ClearRemoteAgentState(info);
            }
        }
    }

    private void OnAgentRemoved(CoopAgentInfo info) =>
        GameThread.RunSafe(() =>
        {
            if (!_disposed) ClearRemoteAgentState(info);
        });

    private void OnAgentsCleared() =>
        GameThread.RunSafe(() =>
        {
            if (!_disposed) ResetAgentStates();
        });

    private void ClearRemoteAgentState(CoopAgentInfo info)
    {
        Guid agentId = info.AgentId;
        if (!_agentStates.TryGetValue(agentId, out RemoteAgentActionState state))
            return;

        _agentStates.Remove(agentId);
        _pendingActionAgentIds.Remove(agentId);
        _retainedGuardAgentIds.Remove(agentId);
        _pendingFootReleaseAgentIds.Remove(agentId);
        ClearPilotSeat(agentId, state);

        if (state.RetainedGuard == null) return;
        Agent agent = info.Agent;
        if (agent == null || agent.Mission != Mission.Current || !agent.IsActive()) return;

        using (new AllowedThread())
        {
            ClearRemoteDefendState(agent, state);
        }
    }

    public void ApplyRemoteGuardStates()
    {
        if (_disposed || Mission.Current == null) return;

        RefreshPilotSeats();
        ApplyPendingRemoteActions();
        ApplyRetainedRemoteGuardStates(
            RemoteGuardTickPhase.BeforeNativeTick);
    }

    public void RefreshRemoteGuardStatesAfterMovement()
    {
        if (_disposed || Mission.Current == null) return;

        ApplyRetainedRemoteGuardStates(
            RemoteGuardTickPhase.AfterMovement);
    }

    public void AdvanceRemoteGuardStatesAfterNativeTick()
    {
        if (_disposed || Mission.Current == null) return;

        RetryFootChannelReleases();
        ApplyRetainedRemoteGuardStates(
            RemoteGuardTickPhase.AfterNativeTick);
    }

    private void ApplyRetainedRemoteGuardStates(
        RemoteGuardTickPhase phase)
    {
        if (_disposed || Mission.Current == null) return;
        if (_retainedGuardAgentIds.Count == 0) return;

        bool afterMovement =
            phase == RemoteGuardTickPhase.AfterMovement;
        bool afterNativeTick =
            phase == RemoteGuardTickPhase.AfterNativeTick;
        List<Guid> staleIds = null;
        using (new AllowedThread())
        {
            foreach (Guid agentId in _retainedGuardAgentIds)
            {
                if (!_agentStates.TryGetValue(
                    agentId,
                    out RemoteAgentActionState state)
                    || state.RetainedGuard == null)
                {
                    (staleIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

                if (agentRegistry.IsLocallyControlled(agentId))
                    continue;

                if (!agentRegistry.TryGetAgentInfo(agentId, out var info))
                {
                    (staleIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

                Agent agent = info.Agent;
                if (agent == null || agent.Mission != Mission.Current || !agent.IsActive())
                {
                    (staleIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }
                RemoteGuardState guardState = state.RetainedGuard;
                if (guardState.Action.Data.Equipment.HasValue
                    && !guardState.Action.Data.Equipment.Value.Matches(agent))
                {
                    ClearRemoteDefendState(agent, state);
                    (staleIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }
                if (!IsAppliedActionAuthorityCurrent(info, guardState.Action.ControllerId,
                    guardState.Action.BattleHostEpoch, guardState.Action.Data.AuthorityRevision))
                {
                    ClearRemoteDefendState(agent, state);
                    (staleIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

#if DEBUG
                MissionActionDiagnostics.RecordRetainedGuardReplay(
                    phase == RemoteGuardTickPhase.BeforeNativeTick
                        ? "before-native"
                        : phase == RemoteGuardTickPhase.AfterMovement
                            ? "after-movement"
                            : "after-native");
#endif
                if (guardState.MountedGuardRearm
                    != MountedGuardRearmPhase.None)
                {
                    ApplyMountedGuardRearm(
                        agent,
                        guardState,
                        phase);
                    continue;
                }

                if (!afterNativeTick)
                {
                    AgentActionData data = guardState.Action.Data;
                    AgentActionData.ApplyDefendMovementFlags(
                        agent,
                        data.DefendFlags);
                    if (!afterMovement)
                    {
                        ApplyRetainedGuardCommand(
                            agent,
                            guardState,
                            restoreNativeGuardState:
                                data.IsPlayerControlled || !agent.HasMount);
                    }
                }

                bool hasGuardReaction =
                    afterNativeTick
                    && HasGuardReactionAction(agent, guardState);
                if (hasGuardReaction)
                {
                    guardState.HasGuardCommand = false;
                }
            }
        }

        if (staleIds == null) return;
        foreach (Guid agentId in staleIds)
        {
            _retainedGuardAgentIds.Remove(agentId);
            if (!_agentStates.TryGetValue(agentId, out RemoteAgentActionState state))
                continue;

            state.RetainedGuard = null;
            RemoveAgentStateIfEmpty(agentId, state);
        }
    }

    public void Receive(AgentActionPacket packet)
    {
        if (packet.AgentIds == null
            || packet.Actions == null
            || packet.Sequences == null
            || packet.AgentIds.Length != packet.Actions.Length
            || packet.AgentIds.Length != packet.Sequences.Length
            || string.IsNullOrEmpty(packet.ControllerId))
        {
            return;
        }

        ObserveHostActionEpoch(packet.BattleHostEpoch);

        // Resolve and apply the whole batch in one game-thread action, matching AgentMovementHandler.
        // Resolving here keeps this ordered behind earlier game-thread spawn/register work.
        GameThread.RunSafe(() =>
        {
            if (_disposed || Mission.Current == null) return;

            bool shouldBufferForHostAssignment =
                ShouldBufferForHostAssignment(packet);
            using (new AllowedThread())
            {
                for (int i = 0; i < packet.AgentIds.Length; i++)
                {
                    Guid agentId = packet.AgentIds[i];
                    long sequence = packet.Sequences[i];
                    if (sequence <= 0 || packet.Actions[i] == null || packet.Actions[i].AuthorityRevision < 0)
                        continue;

                    var action = new RemoteAction(
                        packet.ControllerId,
                        packet.Actions[i],
                        sequence,
                        packet.BattleHostEpoch);

                    if (agentRegistry.IsLocallyControlled(agentId))
                    {
                        RemoveAllPendingRemoteActions(agentId);
                        continue;
                    }

                    RetainEquipmentBaseline(agentId, action);
                    if (!agentRegistry.TryGetAgentInfo(agentId, out var info))
                    {
                        BufferPendingRemoteAction(agentId, action);
                        continue;
                    }

                    if (HasPendingRemoteActionAtOrAfter(agentId, action))
                        continue;

                    RemoteActionApplyResult result = TryApplyRemoteAction(
                        agentId,
                        info,
                        action,
                        removePendingBeforeApply: true);
                    if (result == RemoteActionApplyResult.AgentNotReady
                        || (result == RemoteActionApplyResult.WrongAuthority
                            && shouldBufferForHostAssignment))
                    {
                        BufferPendingRemoteAction(agentId, action);
                    }
                }
            }
        });
    }

    public void HandleBattleHostAssigned(NetworkBattleHostAssigned message)
    {
        if (_disposed) return;
        if (message.MapEventId != BattleSpawnGate.ActiveMapEventId)
            return;
        if (!battleHostRegistry.TryGet(message.MapEventId, out var assignment)
            || assignment.Epoch != message.Epoch
            || assignment.HostControllerId != message.HostControllerId)
        {
            return;
        }

        var presentControllers = new HashSet<string>(
            missionContext.ControllersInMission)
        {
            controllerIdProvider.ControllerId,
            message.HostControllerId
        };

        var candidateAuthorities = new HashSet<string>(
            agentRegistry.GetControllerIds());
        lock (_knownBattleHostControllersGate)
        {
            foreach (string controllerId in _knownBattleHostControllers)
                candidateAuthorities.Add(controllerId);
            _knownBattleHostControllers.Add(message.HostControllerId);
        }

        var absentAuthorities = new List<string>();
        foreach (string controllerId in candidateAuthorities)
        {
            if (string.IsNullOrEmpty(controllerId)
                || presentControllers.Contains(controllerId))
            {
                continue;
            }

            absentAuthorities.Add(controllerId);
        }

        string mapEventId = message.MapEventId;
        string hostControllerId = message.HostControllerId;
        int hostEpoch = message.Epoch;
        GameThread.RunSafe(() =>
        {
            if (_disposed
                || Mission.Current == null
                || BattleSpawnGate.ActiveMapEventId != mapEventId)
            {
                return;
            }

            var directSourceAuthorities = new HashSet<string>(absentAuthorities);
            var lineageSourceAuthorities =
                new HashSet<string>(directSourceAuthorities);
            foreach (var existingLineageByEpoch in _migrationLineages)
            {
                MigrationLineage existingLineage =
                    existingLineageByEpoch.Value;
                bool sameGeneration =
                    existingLineageByEpoch.Key == hostEpoch
                    && existingLineage.HostControllerId == hostControllerId;
                if (sameGeneration
                    || directSourceAuthorities.Contains(
                        existingLineage.HostControllerId))
                {
                    lineageSourceAuthorities.UnionWith(
                        existingLineage.SourceAuthorities);
                }
            }

            _migrationLineages[hostEpoch] =
                new MigrationLineage(
                    hostControllerId,
                    lineageSourceAuthorities);

            List<Guid> inheritedAgentIds = null;
            foreach (var stateByAgent in _agentStates)
            {
                if (!stateByAgent.Value.MigratedAuthority.HasValue)
                    continue;

                MigratedActionAuthority migrated =
                    stateByAgent.Value.MigratedAuthority.Value;
                if (migrated.BattleHostEpoch <= hostEpoch
                    && directSourceAuthorities.Contains(
                        migrated.ControllerId))
                {
                    (inheritedAgentIds ??= new List<Guid>())
                        .Add(stateByAgent.Key);
                }
            }

            foreach (string observedAuthority in directSourceAuthorities)
            {
                foreach (CoopAgentInfo info in agentRegistry.GetAgents(
                    observedAuthority))
                {
                    RemoteAgentActionState state =
                        GetOrCreateAgentState(info.AgentId);
                    if (state.MigratedAuthority.HasValue
                        && state.MigratedAuthority.Value.BattleHostEpoch > hostEpoch)
                    {
                        continue;
                    }

                    state.MigratedAuthority =
                        new MigratedActionAuthority(
                            observedAuthority,
                            info.AuthorityRevision,
                            hostControllerId,
                            hostEpoch);
                }
            }

            if (inheritedAgentIds != null)
            {
                foreach (Guid agentId in inheritedAgentIds)
                {
                    RemoteAgentActionState state = _agentStates[agentId];
                    MigratedActionAuthority inherited =
                        state.MigratedAuthority.Value;
                    state.MigratedAuthority =
                        new MigratedActionAuthority(
                            inherited.ObservedAuthority,
                            inherited.ObservedAuthorityRevision,
                            hostControllerId,
                            hostEpoch);
                }
            }

            if (_appliedMigrationEpoch < hostEpoch)
                _appliedMigrationEpoch = hostEpoch;
        });
    }

    private void ApplyPendingRemoteActions()
    {
        if (_pendingActionAgentIds.Count == 0) return;

        List<Guid> resolvedIds = null;
        int appliedMigrationEpoch = _appliedMigrationEpoch;
        using (new AllowedThread())
        {
            foreach (Guid agentId in _pendingActionAgentIds)
            {
                if (!_agentStates.TryGetValue(
                    agentId,
                    out RemoteAgentActionState state))
                {
                    (resolvedIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

                Dictionary<string, RemoteAction> pendingByController =
                    state.PendingByController;
                if (pendingByController == null
                    || pendingByController.Count == 0)
                {
                    (resolvedIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

                if (agentRegistry.IsLocallyControlled(agentId))
                {
                    (resolvedIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

                if (!agentRegistry.TryGetAgentInfo(agentId, out var info))
                    continue;

                PromotePendingMigration(
                    info,
                    state,
                    pendingByController);
                string authority = GetCurrentActionAuthority(
                    info,
                    out int requiredHostEpoch);
                RemoveExpiredPendingActions(
                    pendingByController,
                    authority,
                    info.AuthorityRevision,
                    requiredHostEpoch,
                    appliedMigrationEpoch);

                bool hasCurrentPending = pendingByController.TryGetValue(
                    authority,
                    out RemoteAction pending);
                if (!hasCurrentPending)
                {
                    if (pendingByController.Count == 0)
                        (resolvedIds ??= new List<Guid>()).Add(agentId);
                    continue;
                }

                RemoteActionApplyResult result = TryApplyRemoteAction(
                    agentId,
                    info,
                    pending,
                    removePendingBeforeApply: false);
                if (result == RemoteActionApplyResult.AgentNotReady)
                    continue;
                if (result == RemoteActionApplyResult.WrongAuthority
                    && pending.BattleHostEpoch > appliedMigrationEpoch)
                {
                    continue;
                }

                pendingByController.Remove(pending.ControllerId);
                if (pendingByController.Count == 0)
                    (resolvedIds ??= new List<Guid>()).Add(agentId);
            }
        }

        if (resolvedIds == null) return;
        foreach (Guid agentId in resolvedIds)
        {
            _pendingActionAgentIds.Remove(agentId);
            if (!_agentStates.TryGetValue(agentId, out RemoteAgentActionState state))
                continue;

            state.PendingByController = null;
            RemoveAgentStateIfEmpty(agentId, state);
        }
    }

    private RemoteActionApplyResult TryApplyRemoteAction(
        Guid agentId,
        CoopAgentInfo info,
        RemoteAction action,
        bool removePendingBeforeApply)
    {
        if (action.BattleHostEpoch == 0 && action.Data.AuthorityRevision != info.AuthorityRevision)
            return action.Data.AuthorityRevision < info.AuthorityRevision
                ? RemoteActionApplyResult.Stale : RemoteActionApplyResult.AgentNotReady;

        if (!IsCurrentActionAuthority(
            info,
            action.ControllerId,
            action.BattleHostEpoch))
        {
            return RemoteActionApplyResult.WrongAuthority;
        }

        if (IsStaleRemoteAction(agentId, action))
        {
            return RemoteActionApplyResult.Stale;
        }

        Agent agent = info.Agent;
        if (agent == null || agent.Mission != Mission.Current || !agent.IsActive())
            return RemoteActionApplyResult.AgentNotReady;

        SetPendingPilotSeat(agentId, GetOrCreateAgentState(agentId), null);
        if (action.Data.EquipmentRevision > 0)
        {
            RemoteAgentActionState state = GetOrCreateAgentState(agentId);
            if (state.EquipmentByAuthority == null
                || !state.EquipmentByAuthority.TryGetValue(
                    (action.ControllerId, action.BattleHostEpoch > 0), out EquipmentBaseline baseline)
                || baseline.AuthorityRevision != action.Data.AuthorityRevision
                || baseline.HostEpoch != action.BattleHostEpoch
                || baseline.Revision < action.Data.EquipmentRevision)
            {
                return RemoteActionApplyResult.AgentNotReady;
            }
            if (baseline.Revision > action.Data.EquipmentRevision)
                return RemoteActionApplyResult.Stale;
            action = new RemoteAction(action.ControllerId,
                action.Data.WithEquipment(baseline.Revision, baseline.Equipment),
                action.Sequence, action.BattleHostEpoch);
        }

        bool pilotSeatReady = TryApplyPilotSeat(info, action, out bool useConflict);
        if (!pilotSeatReady && !useConflict)
            return RemoteActionApplyResult.AgentNotReady;

        // Equipment and its dependent action must become visible in the same game-thread apply.
        if (action.Data.Equipment.HasValue)
        {
            AgentEquipmentData equipment = action.Data.Equipment.Value;
            if (!equipment.TryApplyForAction(agent))
                return RemoteActionApplyResult.AgentNotReady;
            info.RecordAuthoritativeEquipment(equipment);
            info.UsesActionEquipment = true;
        }

        if (removePendingBeforeApply)
            RemovePendingRemoteAction(agentId, action);

        RemoteAgentActionState existingState = GetOrCreateAgentState(agentId);
        int guardActionChannel =
            GetGuardActionChannel(action.Data);
        ActionIndexCache guardAction = guardActionChannel == 0
            ? new ActionIndexCache(action.Data.Action0Index)
            : guardActionChannel == 1
                ? new ActionIndexCache(action.Data.Action1Index)
                : ActionIndexCache.act_none;
        bool hasMountedGuardPresentation =
            action.Data.IsPlayerControlled
            && GetMountedGuardPresentationChannel(action.Data) >= 0;
        RemoteGuardState previousGuard = existingState.RetainedGuard;
        MountedGuardRearmPhase mountedGuardRearm =
            GetMountedGuardRearmPhase(
                agent,
                action.Data,
                guardActionChannel,
                previousGuard);
#if DEBUG
        using (MissionActionDiagnostics.MeasureRemoteApply(
                   agentId,
                   action.Sequence))
#endif
        {
            action.Data.Apply(
                agent,
                agentVisualActionAccessor,
                existingState.ObserveAppliedAction,
                suppressMountedGuardActionTransition: mountedGuardRearm != MountedGuardRearmPhase.None,
                neutralizeMountedGuardDirection:
                    mountedGuardRearm == MountedGuardRearmPhase.NeutralInput
                    || mountedGuardRearm == MountedGuardRearmPhase.NeutralInputObserved);
        }
        // Retained guard cleanup chooses the blend before a handoff attempts to release its channel.
        bool startsChannel0Release = existingState.Channel0Override.ObserveSnapshot(action.Data.HasAction0);
        bool startsChannel1Release = existingState.Channel1Override.ObserveSnapshot(action.Data.HasAction1);
        bool retainsGuard = action.Data.DefendFlags != Agent.MovementControlFlag.None
            || AgentActionData.IsGuardMode(action.Data.GuardMode)
            || (hasMountedGuardPresentation
                && guardAction != ActionIndexCache.act_none);
        RemoteGuardState appliedGuardState;
        if (retainsGuard
            && guardActionChannel < 0
            && previousGuard != null
            && previousGuard.Action.Data.GuardMode
                == action.Data.GuardMode
            && previousGuard.Action.Data.IsMounted
                == action.Data.IsMounted
            && previousGuard.Action.Data.IsPlayerControlled
                == action.Data.IsPlayerControlled
            && !previousGuard.DrivesMountedReactionPresentation)
        {
            appliedGuardState = new RemoteGuardState(
                action,
                previousGuard);
        }
        else
        {
            appliedGuardState = new RemoteGuardState(
                action,
                guardActionChannel,
                guardAction,
                previousGuard);
        }
        appliedGuardState.MountedGuardRearm = mountedGuardRearm;
        if (mountedGuardRearm != MountedGuardRearmPhase.None)
        {
            appliedGuardState.HasGuardCommand = false;
        }
        RecordRemoteActionSequence(agentId, action);
        // A busy seat must not block unrelated equipment or action presentation.
        if (!pilotSeatReady)
            SetPendingPilotSeat(agentId, GetOrCreateAgentState(agentId), action);
        UpdateRemoteGuardState(
            agentId,
            appliedGuardState,
            agent);
        if (startsChannel0Release)
            TryReleaseFootChannel(agentId, agent, 0, ref existingState.Channel0Override);
        if (startsChannel1Release)
            TryReleaseFootChannel(agentId, agent, 1, ref existingState.Channel1Override);
        if (existingState.Channel0Override.IsReleasePending || existingState.Channel1Override.IsReleasePending)
            _pendingFootReleaseAgentIds.Add(agentId);
        else
            _pendingFootReleaseAgentIds.Remove(agentId);

        return RemoteActionApplyResult.Applied;
    }

    private static bool TryReleaseFootChannels(Guid agentId, Agent agent, RemoteAgentActionState state)
    {
        TryReleaseFootChannel(agentId, agent, 0, ref state.Channel0Override);
        TryReleaseFootChannel(agentId, agent, 1, ref state.Channel1Override);
        return state.Channel0Override.IsReleasePending || state.Channel1Override.IsReleasePending;
    }

    private void RetryFootChannelReleases()
    {
        if (_pendingFootReleaseAgentIds.Count == 0) return;

        List<Guid> completed = null;
        using (new AllowedThread())
        {
            foreach (Guid agentId in _pendingFootReleaseAgentIds)
            {
                if (TryFinishFootRelease(agentId))
                    (completed ??= new List<Guid>()).Add(agentId);
            }
        }

        if (completed == null) return;
        foreach (Guid agentId in completed)
        {
            _pendingFootReleaseAgentIds.Remove(agentId);
        }
    }

    private bool TryFinishFootRelease(Guid agentId)
    {
        if (!_agentStates.TryGetValue(agentId, out var state)) return true;

        RemoteActionSequence latest = state.LastSequence.GetValueOrDefault();
        if (state.LastSequence.HasValue
            && !agentRegistry.IsLocallyControlled(agentId)
            && agentRegistry.TryGetAgentInfo(agentId, out var info)
            && info.Agent != null && info.Agent.Mission == Mission.Current && info.Agent.IsActive()
            && IsAppliedActionAuthorityCurrent(info, latest.ControllerId, latest.BattleHostEpoch, latest.AuthorityRevision))
        {
            return !TryReleaseFootChannels(agentId, info.Agent, state);
        }

        state.Channel0Override.CancelRelease();
        state.Channel1Override.CancelRelease();
        return true;
    }

    private bool IsAppliedActionAuthorityCurrent(
        CoopAgentInfo info, string controllerId, int battleHostEpoch, long authorityRevision) =>
        (battleHostEpoch != 0 || authorityRevision == info.AuthorityRevision)
        && IsCurrentActionAuthority(info, controllerId, battleHostEpoch);

    private static void TryReleaseFootChannel(Guid agentId, Agent agent, int channel, ref ActionOverride action)
    {
        if (!action.IsReleasePending) return;

        int appliedIndex = action.Index.Value;
        // A guard reaction can restart independently with the same index.
        if (agent.GetCurrentAction(channel).Index != appliedIndex
            || GuardReactionHandler.IsGuardReaction(agent, channel))
        {
            action.ForgetIfMatches(appliedIndex);
            return;
        }
#if DEBUG
        MissionActionDiagnostics.RecordExternalActionCommand(agentId, agent, channel,
            ActionIndexCache.act_none.Index, startProgress: 0f,
            action.UseGuardReleaseBlend ? AnimFlags.anf_restart : (AnimFlags)0,
            action.UseGuardReleaseBlend ? "retained-guard-release" : "foot-locomotion-release");
#endif
        if (ClearActionOverride(agent, channel, action.UseGuardReleaseBlend))
        {
            action.ForgetIfMatches(appliedIndex);
            return;
        }

        action.ObserveRejectedRelease();
        if (!action.IsReleasePending)
        {
            Logger.Warning("Failed to release action {Action} on channel {Channel} for agent {AgentId}",
                appliedIndex, channel, agentId);
        }
    }

    private static bool ClearActionOverride(Agent agent, int channel, bool useGuardReleaseBlend)
    {
        return useGuardReleaseBlend
            ? agent.SetActionChannel(
                channel,
                ActionIndexCache.act_none,
                ignorePriority: true,
                additionalFlags: AnimFlags.anf_restart,
                blendInPeriod: RetainedGuardReleaseBlendPeriod,
                forceFaceMorphRestart: false)
            : agent.SetActionChannel(channel, ActionIndexCache.act_none, ignorePriority: true);
    }

    private static MountedGuardRearmPhase GetMountedGuardRearmPhase(
        Agent agent,
        AgentActionData data,
        int guardActionChannel,
        RemoteGuardState previousGuard)
    {
        if (agent.Controller != AgentControllerType.None
            || !agent.HasMount
            || !data.IsMounted
            || !data.IsPlayerControlled
            || data.GuardActionIsReaction
            || !AgentActionData.IsGuardMode(data.GuardMode)
            || (data.DefendFlags
                & Agent.MovementControlFlag.DefendBlock) == 0
            || AgentActionData.GetGuardModeFromDefendFlags(
                data.DefendFlags) != data.GuardMode
            || AgentActionData.IsGuardReactionAction(
                agent.GetCurrentActionType(0))
            || AgentActionData.IsGuardReactionAction(
                agent.GetCurrentActionType(1)))
        {
            return MountedGuardRearmPhase.None;
        }

        Agent.GuardMode currentGuardMode =
            guardActionChannel >= 0 && guardActionChannel <= 1
                ? AgentActionData.GetGuardModeFromDefendingAction(
                    agent,
                    guardActionChannel)
                : AgentActionData.GetGuardModeFromDefendingAction(agent);
        if (currentGuardMode == data.GuardMode)
            return MountedGuardRearmPhase.None;

        if (previousGuard != null
            && previousGuard.MountedGuardRearm
                != MountedGuardRearmPhase.None
            && previousGuard.Action.Data.GuardMode
                == data.GuardMode)
        {
            return previousGuard.MountedGuardRearm;
        }

        if (!data.GuardActionIsDefending)
            return MountedGuardRearmPhase.None;

        Agent.GuardMode previousGuardMode =
            previousGuard?.Action.Data.GuardMode
                ?? Agent.GuardMode.None;
        if ((AgentActionData.IsGuardMode(currentGuardMode)
                && currentGuardMode != data.GuardMode)
            || (AgentActionData.IsGuardMode(previousGuardMode)
                && previousGuardMode != data.GuardMode))
        {
            // None-controlled mounted puppets accept the opposite guard sibling
            // after one directionless input cycle.
            return MountedGuardRearmPhase.NeutralInput;
        }

        return MountedGuardRearmPhase.None;
    }

    private static void ApplyMountedGuardRearm(
        Agent agent,
        RemoteGuardState guardState,
        RemoteGuardTickPhase phase)
    {
        AgentActionData data = guardState.Action.Data;
        if (phase == RemoteGuardTickPhase.AfterNativeTick)
        {
            if (guardState.MountedGuardRearm
                == MountedGuardRearmPhase.NeutralInput)
            {
                // This replay runs after the native Agent cycle.
                guardState.MountedGuardRearm =
                    MountedGuardRearmPhase.NeutralInputObserved;
                return;
            }

            if (guardState.MountedGuardRearm
                    == MountedGuardRearmPhase.DesiredInput
                && AgentActionData.GetGuardModeFromDefendingAction(
                    agent) == data.GuardMode)
            {
                guardState.MountedGuardRearm =
                    MountedGuardRearmPhase.None;
                guardState.HasGuardCommand = true;
                guardState.LastCommandedGuardMode = data.GuardMode;
                guardState.LastCommandedMountIndex =
                    agent.MountAgent?.Index ?? -1;
            }
            return;
        }

        if (guardState.MountedGuardRearm
                == MountedGuardRearmPhase.NeutralInput
            || (guardState.MountedGuardRearm
                    == MountedGuardRearmPhase.NeutralInputObserved
                && phase != RemoteGuardTickPhase.AfterMovement))
        {
            return;
        }

        if (guardState.MountedGuardRearm
            == MountedGuardRearmPhase.NeutralInputObserved)
        {
            AgentActionData.ApplyDefendMovementFlags(
                agent,
                data.DefendFlags);
            guardState.MountedGuardRearm =
                MountedGuardRearmPhase.DesiredInput;
            return;
        }

        AgentActionData.ApplyDefendMovementFlags(
            agent,
            data.DefendFlags);
    }

    private void PromotePendingMigration(
        CoopAgentInfo info,
        RemoteAgentActionState state,
        Dictionary<string, RemoteAction> actionsByController)
    {
        int highestReceivedEpoch = Volatile.Read(
            ref _highestReceivedHostActionEpoch);
        foreach (RemoteAction pending in actionsByController.Values)
        {
            if (pending.BattleHostEpoch <= 0
                || pending.BattleHostEpoch < highestReceivedEpoch
                || !_migrationLineages.TryGetValue(
                    pending.BattleHostEpoch,
                    out MigrationLineage lineage)
                || lineage.HostControllerId != pending.ControllerId
                || !lineage.SourceAuthorities.Contains(info.CurrentAuthority)
                || !IsCurrentBattleHostGeneration(
                    pending.ControllerId,
                    pending.BattleHostEpoch))
            {
                continue;
            }

            if (state.MigratedAuthority.HasValue
                && state.MigratedAuthority.Value.BattleHostEpoch
                    > pending.BattleHostEpoch)
            {
                continue;
            }

            state.MigratedAuthority =
                new MigratedActionAuthority(
                    info.CurrentAuthority,
                    info.AuthorityRevision,
                    pending.ControllerId,
                    pending.BattleHostEpoch);
        }
    }

    private void UpdateRemoteGuardState(
        Guid agentId,
        RemoteGuardState guardState,
        Agent agent)
    {
        Agent.MovementControlFlag defendFlags = guardState.Action.Data.DefendFlags;
        Agent.GuardMode guardMode = guardState.Action.Data.GuardMode;

        if (defendFlags != Agent.MovementControlFlag.None
            || AgentActionData.IsGuardMode(guardMode)
            || (guardState.DrivesMountedReactionPresentation
                && guardState.GuardAction != ActionIndexCache.act_none))
        {
            RemoteAgentActionState retainedState = GetOrCreateAgentState(agentId);
            retainedState.RetainedGuard = guardState;
            _retainedGuardAgentIds.Add(agentId);
            return;
        }

        _agentStates.TryGetValue(agentId, out RemoteAgentActionState state);
        ClearRemoteDefendState(agent, state);
        if (state != null)
        {
            state.RetainedGuard = null;
            RemoveAgentStateIfEmpty(agentId, state);
        }
        _retainedGuardAgentIds.Remove(agentId);
    }

    private void ApplyRetainedGuardCommand(
        Agent agent,
        RemoteGuardState guardState,
        bool restoreNativeGuardState)
    {
        Agent.GuardMode guardMode = guardState.Action.Data.GuardMode;
        if (!AgentActionData.IsGuardMode(guardMode))
        {
            return;
        }

        if (HasInterruptingGuardAction(agent, guardState))
        {
            guardState.HasGuardCommand = false;
            return;
        }

        if (HasGuardReactionAction(agent, guardState)
            || guardState.DrivesMountedReactionPresentation)
        {
            return;
        }

        int mountIndex = agent.MountAgent?.Index ?? -1;
        bool reacquiringGuard = !guardState.HasGuardCommand
            && AgentActionData.IsGuardMode(
                guardState.LastCommandedGuardMode);
        bool mountChanged = guardState.HasGuardCommand
            && guardState.LastCommandedMountIndex != mountIndex;
        bool guardModeChanged = guardState.HasGuardCommand
            && guardState.LastCommandedGuardMode != guardMode;
        bool nativeGuardStateMissing =
            restoreNativeGuardState
            && !agent.HasMount
            && agent.CurrentGuardMode != guardMode
            && !HasDefendingAction(agent);

        bool shouldApplyGuardCommand =
            !guardState.HasGuardCommand
            || mountChanged
            || guardModeChanged
            || nativeGuardStateMissing;
        if (shouldApplyGuardCommand)
        {
#if DEBUG
            MissionActionDiagnostics.RecordGuardCommand(
                guardModeChanged);
#endif
            bool forceGuardCommand =
                mountChanged
                || reacquiringGuard
                || nativeGuardStateMissing;
            if (guardModeChanged)
            {
                AgentActionData.ApplyGuardDirectionTransition(
                    agent,
                    guardMode);
            }
            else
            {
                AgentActionData.ApplyGuardState(
                    agent,
                    guardMode,
                    force: forceGuardCommand);
            }
        }

        guardState.HasGuardCommand = true;
        guardState.LastCommandedGuardMode = guardMode;
        guardState.LastCommandedMountIndex = mountIndex;
    }

    private static bool HasInterruptingGuardAction(
        Agent agent,
        RemoteGuardState guardState)
    {
        if (HasGuardReactionAction(agent, guardState))
            return false;

        return IsInterruptingGuardAction(
                agent.GetCurrentActionType(0))
            || IsInterruptingGuardAction(
                agent.GetCurrentActionType(1));
    }

    private static bool HasGuardReactionAction(
        Agent agent,
        RemoteGuardState guardState) =>
        IsGuardReactionAction(agent, 0, guardState)
        || IsGuardReactionAction(agent, 1, guardState);

    private static bool IsGuardReactionAction(
        Agent agent,
        int channel,
        RemoteGuardState guardState)
    {
        Agent.ActionCodeType actionType =
            agent.GetCurrentActionType(channel);
        if (AgentActionData.IsGuardReactionAction(actionType))
            return true;

        ActionIndexCache action = agent.GetCurrentAction(channel);
        return action != ActionIndexCache.act_none
            && (channel != guardState.GuardActionChannel
                || action != guardState.GuardAction)
            && AgentActionData.IsDefendingAction(actionType)
            && agent.GetCurrentActionStage(channel)
                == Agent.ActionStage.DefendParry;
    }

    private static bool HasDefendingAction(Agent agent) =>
        AgentActionData.IsDefendingAction(agent.GetCurrentActionType(0))
        || AgentActionData.IsDefendingAction(agent.GetCurrentActionType(1));

    private static bool IsInterruptingGuardAction(
        Agent.ActionCodeType actionType) =>
        actionType != Agent.ActionCodeType.Other
        && actionType != Agent.ActionCodeType.Idle
        && !AgentActionData.IsDefendingAction(actionType)
        && !AgentActionData.IsGuardReactionAction(actionType);

    private void ClearRetainedGuardAction(
        Agent agent,
        RemoteAgentActionState state)
    {
        RemoteGuardState retainedGuard = state?.RetainedGuard;
        if (retainedGuard == null) return;

        int channel = retainedGuard.GuardActionChannel;
        if (channel < 0 || channel > 1) return;

        ref ActionOverride actionOverride = ref (channel == 0 ? ref state.Channel0Override : ref state.Channel1Override);
        if (actionOverride.IsReleasePending && GuardReactionHandler.IsGuardReaction(agent, channel))
        {
            return;
        }

        ActionIndexCache currentAction = agent.GetCurrentAction(channel);
        bool ownsAgentAction = currentAction == retainedGuard.GuardAction;
        if (ownsAgentAction && actionOverride.IsReleasePending && actionOverride.Index == currentAction.Index)
        {
            actionOverride.UseGuardReleaseBlend = true;
            return;
        }

        if (!ownsAgentAction && currentAction != ActionIndexCache.act_none)
            return;

        if (!ownsAgentAction
            && !agentVisualActionAccessor.IsActionVisible(
                agent,
                channel,
                retainedGuard.GuardAction))
        {
            return;
        }

        // Only clear the action this retained guard owns; leave reactions and attacks alone.
#if DEBUG
        if (MissionActionDiagnostics.AnimationTraceEnabled)
        {
            Guid diagnosticAgentId =
                agentRegistry.TryGetAgentInfo(
                    agent,
                    out CoopAgentInfo diagnosticInfo)
                    ? diagnosticInfo.AgentId
                    : Guid.Empty;
            MissionActionDiagnostics.RecordExternalActionCommand(
                diagnosticAgentId,
                agent,
                channel,
                ActionIndexCache.act_none.Index,
                startProgress: 0f,
                AnimFlags.anf_restart,
                "retained-guard-release");
        }
#endif
        if (ClearActionOverride(agent, channel, useGuardReleaseBlend: true))
            actionOverride.ForgetIfMatches(retainedGuard.GuardAction.Index);
    }

    private void ClearRemoteDefendState(
        Agent agent,
        RemoteAgentActionState state)
    {
        ClearRetainedGuardAction(agent, state);
        AgentActionData.ApplyDefendMovementFlags(
            agent,
            Agent.MovementControlFlag.None);
        AgentActionData.ApplyGuardState(agent, Agent.GuardMode.None);
    }

    private static int GetMountedGuardPresentationChannel(
        AgentActionData data)
    {
        if (!data.IsMounted)
            return -1;

        int channel = data.GuardPresentationChannel;
        return channel >= 0 && channel <= 1 ? channel : -1;
    }

    private static int GetGuardActionChannel(AgentActionData data)
    {
        int channel = data.GuardActionChannel;
        return channel >= 0 && channel <= 1 ? channel : -1;
    }

    private void RetainEquipmentBaseline(Guid agentId, RemoteAction action)
    {
        if (action.Data == null || action.Data.EquipmentRevision <= 0 || !action.Data.Equipment.HasValue
            || IsStaleRemoteAction(agentId, action)) return;
        if (action.BattleHostEpoch == 0
            && agentRegistry.TryGetAgentInfo(agentId, out CoopAgentInfo info)
            && action.Data.AuthorityRevision < info.AuthorityRevision) return;
        RemoteAgentActionState state = GetOrCreateAgentState(agentId);
        // Epoch zero is an ordinary sender role, not an older host generation.
        var authority = (action.ControllerId, action.BattleHostEpoch > 0);
        var baselines = state.EquipmentByAuthority ??=
            new Dictionary<(string ControllerId, bool IsBattleHost), EquipmentBaseline>();
        if (baselines.TryGetValue(authority, out EquipmentBaseline previous)
            && (previous.AuthorityRevision > action.Data.AuthorityRevision
                || (previous.AuthorityRevision == action.Data.AuthorityRevision
                    && (previous.HostEpoch > action.BattleHostEpoch
                        || (previous.HostEpoch == action.BattleHostEpoch
                            && previous.Revision >= action.Data.EquipmentRevision))))) return;
        baselines[authority] = new EquipmentBaseline(
            action.BattleHostEpoch, action.Data.EquipmentRevision, action.Data.Equipment.Value,
            action.Data.AuthorityRevision);
    }

    private void BufferPendingRemoteAction(Guid agentId, RemoteAction action)
    {
        if (action.BattleHostEpoch > 0
            && action.BattleHostEpoch < Volatile.Read(
                ref _highestReceivedHostActionEpoch))
        {
            return;
        }

        RemoteAgentActionState state = GetOrCreateAgentState(agentId);
        Dictionary<string, RemoteAction> actionsByController =
            state.PendingByController;
        if (actionsByController == null)
        {
            actionsByController = new Dictionary<string, RemoteAction>();
            state.PendingByController = actionsByController;
            _pendingActionAgentIds.Add(agentId);
        }

        if (actionsByController.TryGetValue(action.ControllerId, out var existing))
        {
            if (existing.BattleHostEpoch == 0 && action.BattleHostEpoch == 0
                && existing.Data.AuthorityRevision > action.Data.AuthorityRevision) return;
            // A sender's ordinary snapshot can arrive before registration or host assignment.
            if (action.BattleHostEpoch > 0 && existing.BattleHostEpoch > action.BattleHostEpoch)
                return;
            if (existing.Data.AuthorityRevision == action.Data.AuthorityRevision
                && existing.BattleHostEpoch == action.BattleHostEpoch
                && existing.Sequence >= action.Sequence)
                return;
        }

        actionsByController[action.ControllerId] = action;
        if (state.PendingPilotSeat.HasValue)
        {
            RemoteAction deferred = state.PendingPilotSeat.Value;
            if (deferred.ControllerId == action.ControllerId &&
                (action.BattleHostEpoch > deferred.BattleHostEpoch ||
                    HasPendingRemoteActionAtOrAfter(agentId, deferred)))
                SetPendingPilotSeat(agentId, state, null);
        }
    }

    private bool IsStaleRemoteAction(Guid agentId, RemoteAction action)
    {
        return _agentStates.TryGetValue(agentId, out RemoteAgentActionState state)
            && state.LastSequence.HasValue
            && state.LastSequence.Value.ControllerId == action.ControllerId
            && state.LastSequence.Value.BattleHostEpoch == action.BattleHostEpoch
            && (state.LastSequence.Value.AuthorityRevision > action.Data.AuthorityRevision
                || (state.LastSequence.Value.AuthorityRevision == action.Data.AuthorityRevision
                    && state.LastSequence.Value.Sequence >= action.Sequence));
    }

    private bool HasPendingRemoteActionAtOrAfter(
        Guid agentId,
        RemoteAction action)
    {
        return _agentStates.TryGetValue(agentId, out RemoteAgentActionState state)
            && state.PendingByController != null
            && state.PendingByController.TryGetValue(
                action.ControllerId,
                out RemoteAction pending)
            && pending.BattleHostEpoch == action.BattleHostEpoch
            && (pending.Data.AuthorityRevision > action.Data.AuthorityRevision
                || (pending.Data.AuthorityRevision == action.Data.AuthorityRevision
                    && pending.Sequence >= action.Sequence));
    }

    private void RecordRemoteActionSequence(Guid agentId, RemoteAction action)
    {
        GetOrCreateAgentState(agentId).LastSequence =
            new RemoteActionSequence(
                action.ControllerId,
                action.Sequence,
                action.BattleHostEpoch,
                action.Data.AuthorityRevision);
    }

    private void RemovePendingRemoteAction(Guid agentId, RemoteAction action)
    {
        if (!_agentStates.TryGetValue(agentId, out RemoteAgentActionState state)
            || state.PendingByController == null)
        {
            return;
        }

        if (state.PendingByController.TryGetValue(
            action.ControllerId,
            out RemoteAction pending)
            && pending.BattleHostEpoch == action.BattleHostEpoch)
        {
            state.PendingByController.Remove(action.ControllerId);
        }
        if (state.PendingByController.Count == 0)
        {
            state.PendingByController = null;
            _pendingActionAgentIds.Remove(agentId);
        }
        RemoveAgentStateIfEmpty(agentId, state);
    }

    private void RemoveAllPendingRemoteActions(Guid agentId)
    {
        if (!_agentStates.TryGetValue(agentId, out RemoteAgentActionState state))
            return;

        state.PendingByController = null;
        _pendingActionAgentIds.Remove(agentId);
        RemoveAgentStateIfEmpty(agentId, state);
    }

    private void RemoveExpiredPendingActions(
        Dictionary<string, RemoteAction> actionsByController,
        string currentAuthority,
        long authorityRevision,
        int requiredHostEpoch,
        int appliedMigrationEpoch)
    {
        List<string> expiredControllers = null;
        foreach (var pendingByController in actionsByController)
        {
            RemoteAction pending = pendingByController.Value;
            if (pending.BattleHostEpoch > 0
                && pending.BattleHostEpoch < Volatile.Read(
                    ref _highestReceivedHostActionEpoch))
            {
                (expiredControllers ??= new List<string>())
                    .Add(pendingByController.Key);
                continue;
            }

            bool isCurrentAuthority = pending.ControllerId == currentAuthority
                && (requiredHostEpoch == 0
                    || pending.BattleHostEpoch == requiredHostEpoch);
            if (isCurrentAuthority
                || (pending.BattleHostEpoch == 0 && pending.Data.AuthorityRevision > authorityRevision)
                || pending.BattleHostEpoch > appliedMigrationEpoch)
            {
                continue;
            }

            (expiredControllers ??= new List<string>()).Add(pendingByController.Key);
        }

        if (expiredControllers == null) return;
        foreach (string controllerId in expiredControllers)
            actionsByController.Remove(controllerId);
    }

    private bool IsCurrentActionAuthority(
        CoopAgentInfo info,
        string controllerId,
        int battleHostEpoch)
    {
        if (battleHostEpoch > 0
            && battleHostEpoch < Volatile.Read(
                ref _highestReceivedHostActionEpoch))
        {
            return false;
        }

        string authority = GetCurrentActionAuthority(
            info,
            out int requiredHostEpoch);
        return authority == controllerId
            && (requiredHostEpoch != 0
                ? requiredHostEpoch == battleHostEpoch
                : battleHostEpoch == 0
                    || IsCurrentBattleHostGeneration(
                        controllerId,
                        battleHostEpoch));
    }

    private string GetCurrentActionAuthority(
        CoopAgentInfo info,
        out int requiredHostEpoch)
    {
        requiredHostEpoch = 0;
        if (_agentStates.TryGetValue(
            info.AgentId,
            out RemoteAgentActionState state)
            && state.MigratedAuthority.HasValue)
        {
            MigratedActionAuthority migrated =
                state.MigratedAuthority.Value;
            if (migrated.ObservedAuthority == info.CurrentAuthority
                && migrated.ObservedAuthorityRevision == info.AuthorityRevision)
            {
                requiredHostEpoch = migrated.BattleHostEpoch;
                return migrated.ControllerId;
            }

            state.MigratedAuthority = null;
        }

        return info.CurrentAuthority;
    }

    private bool IsCurrentBattleHostGeneration(
        string controllerId,
        int battleHostEpoch)
    {
        string mapEventId = BattleSpawnGate.ActiveMapEventId;
        return mapEventId != null
            && battleHostRegistry.TryGet(mapEventId, out var assignment)
            && assignment.HostControllerId == controllerId
            && assignment.Epoch == battleHostEpoch;
    }

    private bool ShouldBufferForHostAssignment(AgentActionPacket packet)
    {
        if (packet.BattleHostEpoch <= 0)
            return false;

        string mapEventId = BattleSpawnGate.ActiveMapEventId;
        if (mapEventId == null)
            return false;
        if (!battleHostRegistry.TryGet(mapEventId, out var assignment))
            return true;
        if (packet.BattleHostEpoch > assignment.Epoch)
            return true;

        return packet.BattleHostEpoch == assignment.Epoch
            && packet.ControllerId == assignment.HostControllerId;
    }

    private void ObserveHostActionEpoch(int battleHostEpoch)
    {
        if (battleHostEpoch <= 0) return;

        int observed = Volatile.Read(ref _highestReceivedHostActionEpoch);
        while (battleHostEpoch > observed)
        {
            int previous = Interlocked.CompareExchange(
                ref _highestReceivedHostActionEpoch,
                battleHostEpoch,
                observed);
            if (previous == observed)
                return;
            observed = previous;
        }
    }

    private RemoteAgentActionState GetOrCreateAgentState(Guid agentId)
    {
        if (_agentStates.TryGetValue(agentId, out RemoteAgentActionState state))
            return state;

        state = new RemoteAgentActionState();
        _agentStates[agentId] = state;
        return state;
    }

    private void RemoveAgentStateIfEmpty(
        Guid agentId,
        RemoteAgentActionState state)
    {
        if (state.IsEmpty)
            _agentStates.Remove(agentId);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        agentRegistry.AgentBecameLocallyControlled -= OnAgentBecameLocallyControlled;
        agentRegistry.AgentRemoved -= OnAgentRemoved;
        agentRegistry.AgentsCleared -= OnAgentsCleared;
        BindPilotSeats(null, null);
        ResetAgentStates();
        _migrationLineages.Clear();
        lock (_knownBattleHostControllersGate)
        {
            _knownBattleHostControllers.Clear();
        }
    }

    private void ResetAgentStates()
    {
        ClearPilotSeats();
        _agentStates.Clear();
        pilotSeatAgentIds.Clear();
        _pendingActionAgentIds.Clear();
        _retainedGuardAgentIds.Clear();
        _pendingFootReleaseAgentIds.Clear();
        _localAuthorityChanges.Clear();
    }
}
