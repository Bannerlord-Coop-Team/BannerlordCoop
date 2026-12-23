using Common;
using Coop.Api.Messaging;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Locations;
using LiteNetLib;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Missions.Battles;
#if DEBUG
using Missions.Diagnostics;
#endif
using Missions.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public interface IAgentActionHandler : IPacketHandler, IDisposable
{
    void BindPilotSeats(string battleId, ISiegeMachineStateReplicator machineState);
    /// <summary>
    /// [Game thread] Detect discrete action and defend-input changes on the locally authoritative main player.
    /// </summary>
    void PollActions();

    /// <summary>[Game thread] Detect realized action changes after the completed native Agent tick.</summary>
    void PollActionsAfterNativeTick(float elapsedSeconds = 0f);

    /// <summary>[Any thread] Send held defend and guard state for owned agents to a joining peer.</summary>
    void CatchUpJoiner(string controllerId);

    /// <summary>[Game thread] Capture and apply one-shot guard reactions before the display snapshot.</summary>
    void ReplayRemoteGuardReactions();

    /// <summary>[Game thread] Record a locally authoritative blocked melee collision.</summary>
    void ObserveBlockedHit(
        Agent affectedAgent,
        Agent affectorAgent,
        bool isBlocked,
        in Blow blow,
        in AttackCollisionData collisionData);

    /// <summary>[Game thread] Apply queued remote actions and restore retained guard state before native collision.</summary>
    void ApplyRemoteGuardStates();

    /// <summary>
    /// Owned agents seated at a ship station send no action changes: the station machine animates their puppet on every peer,
    /// and a replicated channel action makes the helm drop its pilot. Null turns it off.
    /// </summary>
    void ConfigureStationSeats(IShipStationSeats seats);

    /// <summary>[Game thread] Reapply retained defend input and pending stance after continuous movement replay.</summary>
    void RefreshRemoteGuardStatesAfterMovement();
}

/// <summary>
/// Event-driven animation sync. Where movement is continuous state (polled, smoothed, unreliable), an ACTION is
/// an event — "this agent started a punch/attack/jump" — that plays out locally over time. So instead of polling
/// the full action state every tick and re-applying it (which lost one-frame triggers, fought the local
/// animation, and churned the skeleton), this diffs each owned agent's action channels ON THE GAME THREAD and,
/// only when a DISCRETE action, held defend input, or realized guard state changes, broadcasts it
/// <see cref="DeliveryMethod.ReliableOrdered"/>. The receiver applies the transition and lets the engine advance
/// it. Locomotion (walk/run/idle) is skipped — the movement packet continuously supplies its input and move flags.
/// </summary>
public class AgentActionHandler : IAgentActionHandler
{
    // Packets are also cut by bytes, so they leave as one datagram instead of reliable fragments.
    private const int MaxAgentsPerActionPacket = 8;
    private const float DiscreteActionSpeedDeltaThreshold = 0.001f;
    private const float AmbientActionSpeedDeltaThreshold = 0.05f;
    private const float AmbientActionSpeedSampleIntervalSeconds = 0.25f;

    private readonly IBattleNetwork client;
    private readonly ICommonSerializer serializer;
    private readonly IPacketManager packetManager;
    private readonly IMessageBroker messageBroker;
    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IRemoteAgentActionProcessor remoteActionProcessor;
    private readonly IGuardReactionHandler guardReactionHandler;
    private readonly ILocationNpcAuthorityState locationAuthorityState;

    private IShipStationSeats stationSeats;

    public void ConfigureStationSeats(IShipStationSeats seats) => stationSeats = seats;

    // Outbound observation and sequence share one record because both belong to the local agent's action stream.
    private readonly Dictionary<Guid, LocalAgentActionState> _localAgentStates =
        new Dictionary<Guid, LocalAgentActionState>();

    // Reused each post-tick poll and cleared after it, so no agent reference outlives the frame.
    private readonly List<CoopAgentInfo> polledAgents = new List<CoopAgentInfo>();
    // Built once so sending doesn't allocate a closure every frame.
    private readonly Action<AgentActionPacket, byte[]> sendToAll;

    private float ambientActionSpeedSampleElapsed;
    private bool _disposed;

    internal struct LocalAgentActionState
    {
        public bool HasObservation;
        public AgentEquipmentData? Equipment;
        public AgentEquipmentData? RevisionEquipment;
        public long EquipmentRevision;
        public long BroadcastEquipmentRevision;
        public int EquipmentHostEpoch;
        public long EquipmentAuthorityRevision;
        public int Action0;
        public int Action1;
        public float Action0Speed;
        public float Action1Speed;
        public bool HasAction0PublishedSpeed;
        public bool HasAction1PublishedSpeed;
        public Agent.MovementControlFlag DefendFlags;
        public Agent.GuardMode GuardMode;
        public Agent.GuardMode ActionGuardMode;
        public bool Action0WasExplicitlyDiscrete;
        public bool Action1WasExplicitlyDiscrete;
        public bool HasPublishedAction0;
        public bool HasPublishedAction1;
        public bool Action0WasDefending;
        public bool Action1WasDefending;
        // A sent reaction makes the next guard snapshot explicit so the receiver can resume replay.
        // See AgentActionData.UsesNativeGuardPose.
        public bool SentGuardReaction;
        // The receiver needs the first matching pose after a mounted direction change to rearm.
        // See AgentActionData.UsesNativeGuardPose.
        public bool AwaitingMountedGuardPose;
        public bool IsMounted;
        public bool IsPlayerControlled;
        public bool CrouchMode;
        public bool HasAction0DefendingAction;
        public bool HasAction1DefendingAction;
        public int Action0DefendingAction;
        public int Action1DefendingAction;
        public bool HasInputBoundaryObservation;
        public Agent.MovementControlFlag InputBoundaryDefendFlags;
        public Agent.GuardMode InputBoundaryGuardMode;
        public long Sequence;
        public AgentPilotSeatData? PilotSeat;
    }

    public AgentActionHandler(
        IBattleNetwork client,
        ICommonSerializer serializer,
        IPacketManager packetManager,
        IMessageBroker messageBroker,
        INetworkAgentRegistry agentRegistry,
        IControllerIdProvider controllerIdProvider,
        IRemoteAgentActionProcessor remoteActionProcessor,
        IGuardReactionHandler guardReactionHandler,
        ILocationNpcAuthorityState locationAuthorityState)
    {
        this.client = client;
        this.serializer = serializer;
        this.packetManager = packetManager;
        this.messageBroker = messageBroker;
        this.agentRegistry = agentRegistry;
        this.controllerIdProvider = controllerIdProvider;
        this.remoteActionProcessor = remoteActionProcessor;
        this.guardReactionHandler = guardReactionHandler;
        this.locationAuthorityState = locationAuthorityState;
        sendToAll = (packet, data) => client.SendAll(packet, data);

        this.packetManager.RegisterPacketHandler(this);
        this.messageBroker.Subscribe<BattleHostAssignmentApplied>(Handle_BattleHostAssigned);
        agentRegistry.AgentRemoved += OnAgentRemoved;
        agentRegistry.AgentsCleared += OnAgentsCleared;
    }

    public PacketType PacketType => PacketType.AgentAction;

    public void BindPilotSeats(string battleId, ISiegeMachineStateReplicator machineState) =>
        remoteActionProcessor.BindPilotSeats(battleId, machineState);

    public void PollActions()
    {
        PollActions(afterNativeTick: false, elapsedSeconds: 0f);
    }

    public void PollActionsAfterNativeTick(float elapsedSeconds = 0f)
    {
        PollActions(afterNativeTick: true, elapsedSeconds);
    }

    private void PollActions(bool afterNativeTick, float elapsedSeconds)
    {
#if DEBUG
        using ActionPollMeasurement pollMeasurement =
            MissionActionDiagnostics.MeasurePoll(afterNativeTick);
#endif
        Mission mission = Mission.Current;
        if (mission == null) return;

        // Keep inherited guard state through collision and clear it before capturing the new owner's actions.
        remoteActionProcessor.ClearTransferredAgentStates();

        List<Guid> ids = null;
        List<AgentActionData> actions = null;
        List<long> sequences = null;
        bool sampleAmbientActionSpeed =
            afterNativeTick
            && ShouldSampleAmbientActionSpeed(elapsedSeconds);

        if (afterNativeTick)
        {
            PollOwnedAgents(
                sampleAmbientActionSpeed,
                ref ids,
                ref actions,
                ref sequences);
        }
        else
        {
            Agent mainAgent = mission.MainAgent;
            if (mainAgent == null
                || mainAgent.Controller != AgentControllerType.Player
                || !agentRegistry.TryGetAgentInfo(
                    mainAgent,
                    out CoopAgentInfo mainAgentInfo)
                || !agentRegistry.IsLocallyControlled(mainAgentInfo.AgentId))
            {
                return;
            }

            PollAgentAction(
                mainAgentInfo,
                afterNativeTick: false,
                sampleAmbientActionSpeed: false,
                ref ids,
                ref actions,
                ref sequences);
        }

        if (ids == null) return;

        SendActionPackets(
            controllerIdProvider.ControllerId,
            ids,
            actions,
            sequences,
            client.GetMaxUnreliablePayloadBytes(),
            sendToAll);
    }

    private void PollOwnedAgents(
        bool sampleAmbientActionSpeed,
        ref List<Guid> ids,
        ref List<AgentActionData> actions,
        ref List<long> sequences)
    {
        agentRegistry.GetAgents(controllerIdProvider.ControllerId, polledAgents);
        try
        {
            for (int i = 0; i < polledAgents.Count; i++)
            {
                PollAgentAction(
                    polledAgents[i],
                    afterNativeTick: true,
                    sampleAmbientActionSpeed,
                    ref ids,
                    ref actions,
                    ref sequences);
            }
        }
        finally
        {
            polledAgents.Clear();
        }
    }

    private void PollAgentAction(
        CoopAgentInfo info,
        bool afterNativeTick,
        bool sampleAmbientActionSpeed,
        ref List<Guid> ids,
        ref List<AgentActionData> actions,
        ref List<long> sequences)
    {
        Agent agent = info.Agent;
        // Registered mounts are not action-synced; the rider's MountData owns their presentation.
        bool actionSyncedAgent =
            agent != null
            && agent.Mission != null
            && agent.IsActive()
            && agent.Health > 0
            && !agent.IsMount;
#if DEBUG
        MissionActionDiagnostics.RecordPolledAgent(
            agent,
            actionSyncedAgent);
#endif
        if (!actionSyncedAgent || stationSeats?.IsOwnSeat(info.AgentId) == true) return;

        var actionChannels = new AgentActionData.ActionChannels(agent);
        _localAgentStates.TryGetValue(info.AgentId, out var state);
        bool hadState = state.HasObservation;
        AgentPilotSeatData? pilotSeat = remoteActionProcessor.CapturePilotSeat(info, state.PilotSeat);
        bool pilotSeatChanged = !Nullable.Equals(state.PilotSeat, pilotSeat);
        // Capture again only when the live loadout differs from the last observed one, otherwise reuse it.
        bool equipmentUnchanged = hadState
            && (state.Equipment.HasValue ? state.Equipment.Value.MatchesLive(agent) : !agent.IsHuman);
        AgentEquipmentData? equipment = equipmentUnchanged ? state.Equipment
            : AgentEquipmentData.TryCapture(agent, out var capturedEquipment)
                ? capturedEquipment : (AgentEquipmentData?)null;
        bool equipmentChanged = hadState
            ? !equipmentUnchanged
            : equipment.HasValue
                && (equipment.Value.MainHandIndex != (int)EquipmentIndex.None
                    || equipment.Value.OffHandIndex != (int)EquipmentIndex.None);
        equipmentChanged |= equipment.HasValue && state.EquipmentRevision > 0
            && (state.EquipmentHostEpoch != remoteActionProcessor.GetOutgoingBattleHostEpoch()
                || state.EquipmentAuthorityRevision != info.AuthorityRevision
                || state.BroadcastEquipmentRevision != state.EquipmentRevision);
        bool isPlayerControlled =
            agent.Controller == AgentControllerType.Player;
        bool crouchMode = AgentActionData.CaptureCrouchMode(agent);
        bool crouchChanged = hadState ? state.CrouchMode != crouchMode : crouchMode;
        bool isMounted = agent.HasMount;
        AgentActionData.FootLocomotionChannels footLocomotion = CaptureFootLocomotion(agent, actionChannels);
        bool retainInputBoundary =
            afterNativeTick
            && isPlayerControlled
            && agent == Mission.Current.MainAgent
            && state.HasInputBoundaryObservation;
        var observedGuard = AgentActionData.ObserveDefendingAction(agent, actionChannels);
        Agent.MovementControlFlag defendFlags;
        Agent.GuardMode guardMode;
        if (!afterNativeTick && isPlayerControlled)
        {
            defendFlags = AgentActionData.GetDefendMovementFlags(
                agent.MovementFlags);
            guardMode = GetPlayerInputGuardMode(
                agent,
                defendFlags,
                observedGuard.Mode,
                hadState
                    ? state.GuardMode
                    : Agent.GuardMode.None);
        }
        else if (retainInputBoundary)
        {
            defendFlags = state.InputBoundaryDefendFlags;
            guardMode = state.InputBoundaryGuardMode;
        }
        else
        {
            defendFlags =
                AgentActionData.GetEffectiveDefendMovementFlags(agent, actionChannels);
            guardMode = GetEffectiveGuardMode(
                info.AgentId,
                agent,
                defendFlags,
                observedGuard.Mode);
        }
        if (!afterNativeTick && isPlayerControlled)
        {
            state.HasInputBoundaryObservation = true;
            state.InputBoundaryDefendFlags = defendFlags;
            state.InputBoundaryGuardMode = guardMode;
        }
        else if (!isPlayerControlled
            || agent != Mission.Current.MainAgent)
        {
            state.HasInputBoundaryObservation = false;
            state.InputBoundaryDefendFlags =
                Agent.MovementControlFlag.None;
            state.InputBoundaryGuardMode = Agent.GuardMode.None;
        }
        bool defendChanged;
        if (hadState)
        {
            defendChanged = isMounted
                ? HasDefendStateChanged(
                    state.DefendFlags,
                    defendFlags,
                    state.GuardMode,
                    guardMode)
                : state.DefendFlags != defendFlags;
        }
        else
        {
            defendChanged = defendFlags != Agent.MovementControlFlag.None;
        }

        bool guardChanged;
        if (hadState)
        {
            guardChanged = state.GuardMode != guardMode;
        }
        else
        {
            guardChanged = AgentActionData.IsGuardMode(guardMode);
        }

        bool hasHeldGuardInput = AgentActionData.IsGuardInputHeld(defendFlags, guardMode);
        bool guardWasOrIsHeld = hadState && (hasHeldGuardInput
            || AgentActionData.IsGuardInputHeld(state.DefendFlags, state.GuardMode));
        bool guardedMountStateChanged = guardWasOrIsHeld && state.IsMounted != isMounted;
        bool guardedControllerRoleChanged = guardWasOrIsHeld && state.IsPlayerControlled != isPlayerControlled;
        bool action0Changed = !hadState || state.Action0 != actionChannels.Channel0.Index;
        bool action1Changed = !hadState || state.Action1 != actionChannels.Channel1.Index;
        bool isOrderIssuer = agent == Mission.Current.MainAgent;
        bool orderGesture = IsOrderGestureOwnedByVoice(isOrderIssuer, actionChannels);
        bool action0Discrete = IsDiscreteAction(actionChannels.Channel0);
        bool action1Discrete = IsDiscreteAction(actionChannels.Channel1);

        // Native command actions are untyped, so recognize the main agent's order gesture by action name.
        if (isOrderIssuer)
        {
            action0Discrete |= AgentActionData.IsOrderGestureAction(actionChannels.Channel0.Index);
            action1Discrete |= AgentActionData.IsOrderGestureAction(actionChannels.Channel1.Index);
        }
        // Sending the same gesture as a discrete action would restart it after voice replay.
        if (orderGesture) action1Discrete = false;

        // Point-driven location performances replicate semantically. Only non-point ambient actions use this stream.
        bool locationAmbientAgent =
            locationAuthorityState.IsCoopLocationMissionActive
            && !isPlayerControlled
            && agent.CurrentlyUsedGameObject == null;
        bool heldGuardUnchanged = hadState && !defendChanged && !guardChanged && hasHeldGuardInput;
        bool guardContextChanged = guardedMountStateChanged || guardedControllerRoleChanged || equipmentChanged;
        int guardReactionChannel = GetGuardReactionChannel(agent, actionChannels, hadState, state);
        bool hasGuardReaction = guardReactionChannel >= 0;
        bool mountedGuardActive = isPlayerControlled && isMounted && AgentActionData.IsGuardMode(guardMode);
        bool matchingMountedPose = mountedGuardActive && !hasGuardReaction && observedGuard.Mode == guardMode
            && observedGuard.Channel == AgentActionData.SelectGuardChannels(actionChannels, isMounted).Action;
        int heldGuardChannel = GetNativeHeldGuardChannel(agent, actionChannels, defendFlags, guardMode, observedGuard);
        var (omittedGuardChannel, publishMountedGuardPose, awaitingMountedGuardPose) = GetGuardPublication(
            heldGuardChannel,
            in state,
            mountedGuard: (Active: mountedGuardActive, MatchingPose: matchingMountedPose, DirectionChanged: guardChanged),
            requiresExplicitSnapshot: !heldGuardUnchanged || guardContextChanged || hasGuardReaction);
        bool publishAction0Speed =
            omittedGuardChannel != 0 && CanPublishActionSpeed(
                actionChannels.Channel0.Index,
                action0Discrete,
                locationAmbientAgent);
        bool publishAction1Speed =
            omittedGuardChannel != 1 && CanPublishActionSpeed(
                actionChannels.Channel1.Index,
                action1Discrete,
                locationAmbientAgent);
        float action0Speed = ReadActionSpeed(
            agent,
            channel: 0,
            publishAction0Speed,
            action0Discrete,
            sampleAmbientActionSpeed,
            hadState,
            action0Changed,
            state.HasAction0PublishedSpeed,
            state.Action0Speed,
            out bool action0SpeedChanged);
        float action1Speed = ReadActionSpeed(
            agent,
            channel: 1,
            publishAction1Speed,
            action1Discrete,
            sampleAmbientActionSpeed,
            hadState,
            action1Changed,
            state.HasAction1PublishedSpeed,
            state.Action1Speed,
            out bool action1SpeedChanged);
        bool releasesFootChannel =
            (state.HasPublishedAction0 && AgentActionData.ReleasesFootChannel(
                footLocomotion, 0, actionChannels.Channel0.Index))
            || (state.HasPublishedAction1 && AgentActionData.ReleasesFootChannel(
                footLocomotion, 1, actionChannels.Channel1.Index));
        bool shouldPublishState = defendChanged || guardChanged || guardedMountStateChanged
            || guardedControllerRoleChanged || publishMountedGuardPose || crouchChanged
            || equipmentChanged || pilotSeatChanged || releasesFootChannel;
        if (!action0Changed && !action1Changed
            && !action0SpeedChanged && !action1SpeedChanged && !shouldPublishState)
        {
            if (hadState)
            {
                state.DefendFlags = defendFlags;
                state.HasAction0PublishedSpeed &= publishAction0Speed;
                state.HasAction1PublishedSpeed &= publishAction1Speed;
                state.ActionGuardMode = observedGuard.Mode;
                _localAgentStates[info.AgentId] = state;
            }
            return;
        }

        bool action0Defending =
            AgentActionData.IsDefendingAction(actionChannels.Channel0.Type);
        bool action1Defending =
            AgentActionData.IsDefendingAction(actionChannels.Channel1.Type);
        bool heldMountedGuardUnchanged = isMounted && heldGuardUnchanged;
        bool action0GuardLocomotionChurn =
            IsMountedGuardLocomotionChurn(
                heldMountedGuardUnchanged,
                action0Changed,
                actionChannels.Channel0.Index,
                action0Discrete,
                action0Defending,
                state.Action0WasDefending,
                state.HasAction0DefendingAction,
                state.Action0DefendingAction);
        bool action1GuardLocomotionChurn =
            IsMountedGuardLocomotionChurn(
                heldMountedGuardUnchanged,
                action1Changed,
                actionChannels.Channel1.Index,
                action1Discrete,
                action1Defending,
                state.Action1WasDefending,
                state.HasAction1DefendingAction,
                state.Action1DefendingAction);

        // Defend input and realized guard state can change before the animation index, so send them explicitly too.
        bool discreteActionChanged =
            HasPublishableActionChanged(
                action0Changed,
                omittedGuardChannel == 0 || action0GuardLocomotionChurn,
                action0Discrete,
                locationAmbientAgent,
                hadState && state.Action0WasExplicitlyDiscrete,
                action0SpeedChanged)
            || (!orderGesture && HasPublishableActionChanged(
                action1Changed,
                omittedGuardChannel == 1 || action1GuardLocomotionChurn,
                action1Discrete,
                locationAmbientAgent,
                hadState && state.Action1WasExplicitlyDiscrete,
                action1SpeedChanged));
        bool broadcast = shouldPublishState || discreteActionChanged;
        state.HasObservation = true;
        state.PilotSeat = pilotSeat;
        state.Equipment = equipment;
        state.Action0 = actionChannels.Channel0.Index;
        state.Action1 = actionChannels.Channel1.Index;
        UpdateActionSpeedObservation(
            ref state.Action0Speed,
            ref state.HasAction0PublishedSpeed,
            publishAction0Speed,
            broadcast,
            action0Speed);
        UpdateActionSpeedObservation(
            ref state.Action1Speed,
            ref state.HasAction1PublishedSpeed,
            publishAction1Speed,
            broadcast,
            action1Speed);
        state.DefendFlags = defendFlags;
        state.GuardMode = guardMode;
        state.ActionGuardMode = observedGuard.Mode;
        state.Action0WasExplicitlyDiscrete = omittedGuardChannel != 0 && action0Discrete;
        state.Action1WasExplicitlyDiscrete = omittedGuardChannel != 1 && action1Discrete;
        state.Action0WasDefending = action0Defending;
        state.Action1WasDefending = action1Defending;
        state.IsMounted = isMounted;
        state.IsPlayerControlled = isPlayerControlled;
        state.CrouchMode = crouchMode;
        UpdateDefendingAction(
            actionChannels.Channel0,
            ref state.HasAction0DefendingAction,
            ref state.Action0DefendingAction);
        UpdateDefendingAction(
            actionChannels.Channel1,
            ref state.HasAction1DefendingAction,
            ref state.Action1DefendingAction);
        if (!hasHeldGuardInput)
        {
            state.HasAction0DefendingAction = false;
            state.HasAction1DefendingAction = false;
        }
        if (!broadcast)
        {
            _localAgentStates[info.AgentId] = state;
            return;
        }

        var actionData = new AgentActionData(
            agent,
            actionChannels,
            defendFlags,
            guardMode,
            guardReactionChannel,
            publishAction0Speed ? action0Speed : (float?)null,
            publishAction1Speed ? action1Speed : (float?)null,
            equipment,
            omittedGuardChannel,
            footLocomotion,
            crouchMode,
            omitOrderGesture: orderGesture);
        // A settled guard omission can leave the previous replicated pose installed.
        if (omittedGuardChannel != 0)
            state.HasPublishedAction0 = actionData.PublishesActionOn(0);
        if (omittedGuardChannel != 1)
            state.HasPublishedAction1 = actionData.PublishesActionOn(1);
        state.SentGuardReaction = hasGuardReaction;
        state.AwaitingMountedGuardPose = awaitingMountedGuardPose;
        _localAgentStates[info.AgentId] = state;
#if DEBUG
        MissionActionDiagnostics.RecordActionUpdate();
#endif
        long sequence = NextActionSequence(info.AgentId);
        actionData = PrepareEquipmentSnapshot(info, actionData.WithPilotSeat(pilotSeat), catchUp: false);
#if DEBUG
        MissionActionDiagnostics.RecordOutboundAction();
#endif
        (ids ??= new List<Guid>()).Add(info.AgentId);
        (actions ??= new List<AgentActionData>()).Add(actionData);
        (sequences ??= new List<long>()).Add(sequence);
    }

    public void CatchUpJoiner(string controllerId)
    {
        GameThread.RunSafe(() =>
        {
            if (_disposed || Mission.Current == null) return;

            List<Guid> ids = null;
            List<AgentActionData> actions = null;
            List<long> sequences = null;

            foreach (var info in agentRegistry.GetAgents(controllerIdProvider.ControllerId))
            {
                Agent agent = info.Agent;
                if (agent == null || agent.Mission == null || !agent.IsActive() || agent.Health <= 0 || agent.IsMount)
                    continue;

                _localAgentStates.TryGetValue(
                    info.AgentId,
                    out LocalAgentActionState state);
                AgentPilotSeatData? pilotSeat = remoteActionProcessor.CapturePilotSeat(info, state.PilotSeat);
                bool useInputBoundary =
                    agent.Controller == AgentControllerType.Player
                    && state.HasInputBoundaryObservation;
                var actionChannels = new AgentActionData.ActionChannels(agent);
                var observedGuard = AgentActionData.ObserveDefendingAction(agent, actionChannels);
                Agent.MovementControlFlag defendFlags;
                Agent.GuardMode guardMode;
                if (useInputBoundary)
                {
                    defendFlags = state.InputBoundaryDefendFlags;
                    guardMode = state.InputBoundaryGuardMode;
                }
                else
                {
                    defendFlags =
                        AgentActionData.GetEffectiveDefendMovementFlags(agent, actionChannels);
                    guardMode = GetEffectiveGuardMode(
                        info.AgentId,
                        agent,
                        defendFlags,
                        observedGuard.Mode);
                }
                // Settlement NPCs hold persistent non-point ambient loops a joiner never saw start —
                // its puppet would idle until the NEXT transition. Send their current action too,
                // not only held defend/guard state. Point users are excluded: the joiner's spawn
                // record carries the used point id and the local point animates the puppet.
                bool locationAmbient =
                    locationAuthorityState.IsCoopLocationMissionActive
                    && agent.Controller != AgentControllerType.Player
                    && agent.CurrentlyUsedGameObject == null
                    && (actionChannels.Channel0.Index != ActionIndexCache.act_none.Index
                        || actionChannels.Channel1.Index != ActionIndexCache.act_none.Index);
                bool crouchMode = AgentActionData.CaptureCrouchMode(agent);
                bool hasEquipment = AgentEquipmentData.TryCapture(agent, out var equipment);
                if (!AgentActionData.IsGuardInputHeld(defendFlags, guardMode)
                    && !locationAmbient
                    && !crouchMode
                    && !pilotSeat.HasValue
                    && !hasEquipment)
                    continue;

                AgentActionData.FootLocomotionChannels footLocomotion = CaptureFootLocomotion(agent, actionChannels);
                int omittedGuardChannel = GetNativeHeldGuardChannel(agent, actionChannels, defendFlags, guardMode, observedGuard);
                var snapshot = new AgentActionData(agent, actionChannels, defendFlags, guardMode,
                    guardReactionChannel: -1,
                    action0Speed: omittedGuardChannel == 0
                        ? null : AgentActionData.GetCurrentActionSpeed(agent, 0),
                    action1Speed: omittedGuardChannel == 1
                        ? null : AgentActionData.GetCurrentActionSpeed(agent, 1),
                    capturedEquipment: hasEquipment ? equipment : null,
                    omittedGuardChannel: omittedGuardChannel,
                    footLocomotion: footLocomotion,
                    crouchMode: crouchMode,
                    omitOrderGesture: IsOrderGestureOwnedByVoice(agent == Mission.Current.MainAgent, actionChannels));
                // Catch-up reaches only the joiner, so only a broadcast can clear an override for every peer.
                state.HasPublishedAction0 |= snapshot.PublishesActionOn(0);
                state.HasPublishedAction1 |= snapshot.PublishesActionOn(1);
                _localAgentStates[info.AgentId] = state;

                (ids ??= new List<Guid>()).Add(info.AgentId);
                (actions ??= new List<AgentActionData>()).Add(
                    PrepareEquipmentSnapshot(info, snapshot.WithPilotSeat(pilotSeat), catchUp: true));
                (sequences ??= new List<long>()).Add(NextActionSequence(info.AgentId));
            }

            if (ids == null) return;
            SendActionPackets(
                controllerIdProvider.ControllerId,
                ids,
                actions,
                sequences,
                client.GetMaxUnreliablePayloadBytes(controllerId),
                (packet, data) => client.Send(controllerId, packet, data));
        });
    }

    private AgentActionData PrepareEquipmentSnapshot(
        CoopAgentInfo info, AgentActionData action, bool catchUp)
    {
        // Host epochs scope host actions; ordinary senders use the retained agent authority revision.
        long authorityRevision = remoteActionProcessor.GetOutgoingBattleHostEpoch() == 0
            ? info.AuthorityRevision : 0;
        if (!action.Equipment.HasValue) return action.WithEquipment(0, null, authorityRevision);
        _localAgentStates.TryGetValue(info.AgentId, out LocalAgentActionState state);
        int epoch = remoteActionProcessor.GetOutgoingBattleHostEpoch();
        if (state.EquipmentRevision == 0
            || !Nullable.Equals(state.RevisionEquipment, action.Equipment)
            || state.EquipmentHostEpoch != epoch
            || state.EquipmentAuthorityRevision != info.AuthorityRevision)
        {
            state.EquipmentRevision++;
            state.RevisionEquipment = action.Equipment;
            state.EquipmentHostEpoch = epoch;
            state.EquipmentAuthorityRevision = info.AuthorityRevision;
        }
        bool includeEquipment = catchUp || state.BroadcastEquipmentRevision != state.EquipmentRevision;
        // A baseline sent to one joiner has not been published to the existing peers.
        if (!catchUp) state.BroadcastEquipmentRevision = state.EquipmentRevision;
        _localAgentStates[info.AgentId] = state;
        return action.WithEquipment(state.EquipmentRevision, includeEquipment ? action.Equipment : null,
            authorityRevision);
    }

    private void SendActionPackets(
        string controllerId,
        List<Guid> ids,
        List<AgentActionData> actions,
        List<long> sequences,
        int maxPacketBytes,
        Action<AgentActionPacket, byte[]> send)
    {
        // Direct routes cap at 1000 B, under the 1020 B reliable limit, and relay budgets include the relay wrapper.
        int battleHostEpoch = remoteActionProcessor.GetOutgoingBattleHostEpoch();
        for (int start = 0; start < ids.Count;)
        {
            int count = Math.Min(MaxAgentsPerActionPacket, ids.Count - start);
            AgentActionPacket packet = CreateActionPacket(
                controllerId, ids, actions, sequences, start, count, battleHostEpoch);
            byte[] data = serializer.Serialize(packet);
            while (count > 1 && maxPacketBytes > 0 && data.Length > maxPacketBytes)
            {
                // Entries vary in size (equipment snapshots), so shrink by the overshoot and measure again.
                count = Math.Max(1, Math.Min(count - 1, (count * maxPacketBytes) / data.Length));
                packet = CreateActionPacket(
                    controllerId, ids, actions, sequences, start, count, battleHostEpoch);
                data = serializer.Serialize(packet);
            }
#if DEBUG
            MissionActionDiagnostics.RecordActionPacketSent(packet, data.Length);
            MissionActionDiagnostics.RecordAnimationEvidenceSent(packet, data);
#endif
            send(packet, data);
            start += count;
        }
    }

    private static AgentActionPacket CreateActionPacket(
        string controllerId,
        List<Guid> ids,
        List<AgentActionData> actions,
        List<long> sequences,
        int start,
        int count,
        int battleHostEpoch)
    {
        var idChunk = new Guid[count];
        var dataChunk = new AgentActionData[count];
        var sequenceChunk = new long[count];
        ids.CopyTo(start, idChunk, 0, count);
        actions.CopyTo(start, dataChunk, 0, count);
        sequences.CopyTo(start, sequenceChunk, 0, count);
        return new AgentActionPacket(
            controllerId,
            idChunk,
            dataChunk,
            sequenceChunk,
            battleHostEpoch);
    }

    private long NextActionSequence(Guid agentId)
    {
        _localAgentStates.TryGetValue(agentId, out var state);
        state.Sequence++;
        _localAgentStates[agentId] = state;
        return state.Sequence;
    }

    public void ApplyRemoteGuardStates()
    {
        remoteActionProcessor.ApplyRemoteGuardStates();
    }

    public void RefreshRemoteGuardStatesAfterMovement()
    {
        remoteActionProcessor.RefreshRemoteGuardStatesAfterMovement();
    }

    public void ReplayRemoteGuardReactions()
    {
        guardReactionHandler.ProcessPendingReactions();
        remoteActionProcessor.AdvanceRemoteGuardStatesAfterNativeTick();
    }

    public void ObserveBlockedHit(
        Agent affectedAgent,
        Agent affectorAgent,
        bool isBlocked,
        in Blow blow,
        in AttackCollisionData collisionData)
    {
        if (isBlocked
            && affectedAgent != null
            && affectorAgent != null
            && agentRegistry.IsLocallyControlled(affectorAgent))
        {
            messageBroker.Publish(
                this,
                new LocalAgentGuardedHit(
                    affectedAgent,
                    affectorAgent,
                    in blow,
                    in collisionData));
        }

        guardReactionHandler.ObserveBlockedHit(
            affectedAgent,
            affectorAgent,
            isBlocked,
            blow.IsMissile,
            collisionData.CollisionResult,
            remoteActionProcessor.GetOutgoingBattleHostEpoch());
    }

    // Only removal drops the state: an authority move keeps it so the sequence stays increasing if authority returns.
    private void OnAgentRemoved(CoopAgentInfo info) =>
        GameThread.RunSafe(() =>
        {
            if (!_disposed) _localAgentStates.Remove(info.AgentId);
        });

    private void OnAgentsCleared() =>
        GameThread.RunSafe(() =>
        {
            if (!_disposed) _localAgentStates.Clear();
        });

    internal bool HasLocalActionState(Guid agentId) => _localAgentStates.ContainsKey(agentId);

    private void Handle_BattleHostAssigned(
        MessagePayload<BattleHostAssignmentApplied> payload)
    {
        if (_disposed) return;

        remoteActionProcessor.HandleBattleHostAssigned(payload.What.Assignment);
    }

    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        if (_disposed) return;

        remoteActionProcessor.Receive((AgentActionPacket)packet);
    }

    private AgentActionData.FootLocomotionChannels CaptureFootLocomotion(
        Agent agent, AgentActionData.ActionChannels actionChannels)
    {
        // Only ordinary human agents outside coop location missions, without mounts or game-object
        // control, use native foot locomotion.
        if (!agent.IsHuman || agent.HasMount || locationAuthorityState.IsCoopLocationMissionActive
            || agent.CurrentlyUsedGameObject != null)
            return AgentActionData.FootLocomotionChannels.None;

        var channels = AgentActionData.FootLocomotionChannels.Captured;
        if (IsFootLocomotionChannel(actionChannels.Channel0))
            channels |= AgentActionData.FootLocomotionChannels.Channel0;
        if (IsFootLocomotionChannel(actionChannels.Channel1))
            channels |= AgentActionData.FootLocomotionChannels.Channel1;
        return channels;
    }

    private static bool IsFootLocomotionChannel(AgentActionData.ActionChannel action) =>
        action.Index >= 0 && (action.Type == Agent.ActionCodeType.Idle
            || (action.Type == Agent.ActionCodeType.Other && AgentActionData.IsFootLocomotionAction(action.Index)));

    internal static bool IsFootLocomotion(string actionName) =>
        actionName == "act_idle"
        || actionName.StartsWith("act_walk_", StringComparison.Ordinal)
        || actionName.StartsWith("act_run_", StringComparison.Ordinal)
        || actionName.StartsWith("act_turn_", StringComparison.Ordinal)
        || actionName.StartsWith("act_crouch_walk_", StringComparison.Ordinal)
        || actionName.StartsWith("act_crouch_run_", StringComparison.Ordinal)
        || actionName.StartsWith("act_crouch_turn_", StringComparison.Ordinal);

    private static bool CanPublishActionSpeed(
        int action,
        bool actionDiscrete,
        bool locationAmbientAgent)
    {
        return action >= 0
            && (actionDiscrete || locationAmbientAgent);
    }

    private bool ShouldSampleAmbientActionSpeed(float elapsedSeconds)
    {
        ambientActionSpeedSampleElapsed += Math.Max(0f, elapsedSeconds);
        if (ambientActionSpeedSampleElapsed
            < AmbientActionSpeedSampleIntervalSeconds)
        {
            return false;
        }

        ambientActionSpeedSampleElapsed %=
            AmbientActionSpeedSampleIntervalSeconds;
        return true;
    }

    private static float ReadActionSpeed(
        Agent agent,
        int channel,
        bool publishActionSpeed,
        bool actionDiscrete,
        bool sampleAmbientActionSpeed,
        bool hadState,
        bool actionChanged,
        bool hasPublishedSpeed,
        float previousSpeed,
        out bool speedChanged)
    {
        if (!publishActionSpeed)
        {
            speedChanged = false;
            return 1f;
        }

        bool readSpeed = actionDiscrete
            || sampleAmbientActionSpeed
            || actionChanged
            || !hasPublishedSpeed;
        if (!readSpeed)
        {
            speedChanged = false;
            return previousSpeed;
        }

        float speed = AgentActionData.GetCurrentActionSpeed(
            agent,
            channel);
        float threshold = actionDiscrete
            ? DiscreteActionSpeedDeltaThreshold
            : AmbientActionSpeedDeltaThreshold;
        speedChanged =
            hadState
            && !actionChanged
            && (!hasPublishedSpeed
                || Math.Abs(previousSpeed - speed) > threshold);
        return speed;
    }

    private static bool HasPublishableActionChanged(
        bool actionChanged,
        bool suppressActionTransition,
        bool actionDiscrete,
        bool locationAmbientAgent,
        bool actionWasExplicitlyDiscrete,
        bool actionSpeedChanged)
    {
        return actionSpeedChanged
            || (actionChanged
                && !suppressActionTransition
                && (actionDiscrete
                    || locationAmbientAgent
                    || actionWasExplicitlyDiscrete));
    }

    internal static (int OmittedGuardChannel, bool PublishMountedPose, bool AwaitingMountedPose) GetGuardPublication(
        int heldGuardChannel,
        in LocalAgentActionState previous,
        (bool Active, bool MatchingPose, bool DirectionChanged) mountedGuard,
        bool requiresExplicitSnapshot)
    {
        // The receiver can still be waiting for the realized pose when the action index has not changed.
        bool publishMountedPose = previous.AwaitingMountedGuardPose && mountedGuard.MatchingPose;

        // An explicitly replicated attack or use still needs its outgoing transition on that channel.
        bool heldChannelHadNonDefendingSnapshot = heldGuardChannel switch
        {
            0 => previous.Action0WasExplicitlyDiscrete && !previous.Action0WasDefending,
            1 => previous.Action1WasExplicitlyDiscrete && !previous.Action1WasDefending,
            _ => false,
        };
        bool sendGuardSnapshot = requiresExplicitSnapshot || publishMountedPose
            || previous.SentGuardReaction || heldChannelHadNonDefendingSnapshot;
        int omittedGuardChannel = sendGuardSnapshot ? -1 : heldGuardChannel;
        bool sentMountedPose = mountedGuard.MatchingPose && omittedGuardChannel < 0;
        bool awaitingMountedPose = mountedGuard.Active && (mountedGuard.DirectionChanged || previous.AwaitingMountedGuardPose)
            && !sentMountedPose;
        return (omittedGuardChannel, publishMountedPose, awaitingMountedPose);
    }

    // Return the settled channel the receiver can rebuild from input, or -1 when neither can be omitted.
    private static int GetNativeHeldGuardChannel(
        Agent agent,
        AgentActionData.ActionChannels channels,
        Agent.MovementControlFlag defendFlags,
        Agent.GuardMode guardMode,
        (Agent.GuardMode Mode, int Channel) observedGuard)
    {
        if (agent.Controller != AgentControllerType.Player
            || defendFlags == Agent.MovementControlFlag.None
            || !AgentActionData.IsSettledGuard(agent, observedGuard, guardMode))
            return -1;

        int channel = observedGuard.Channel;
        if (channels.ForChannel(channel).Index < 0) return -1;

        int otherChannel = 1 - channel;
        // A second guard or reaction needs both snapshots so the receiver can reproduce both channels.
        if (AgentActionData.IsGuardPresentationAction(channels.ForChannel(otherChannel).Type)) return -1;
        return channel;
    }

    private static void UpdateActionSpeedObservation(
        ref float publishedSpeed,
        ref bool hasPublishedSpeed,
        bool publishActionSpeed,
        bool broadcast,
        float observedSpeed)
    {
        if (!publishActionSpeed)
        {
            hasPublishedSpeed = false;
            return;
        }

        if (!broadcast) return;

        publishedSpeed = observedSpeed;
        hasPublishedSpeed = true;
    }

    // Ranged siege use is also Other; recognize its actions without publishing ordinary locomotion.
    private static bool IsDiscreteAction(AgentActionData.ActionChannel action) =>
        IsDiscreteActionType(action.Type) || AgentActionData.IsRangedSiegeUsageAction(action.Index);

    private static bool IsOrderGestureOwnedByVoice(bool isMainAgent, AgentActionData.ActionChannels actions) =>
        isMainAgent && AgentActionData.IsVoiceReplayedOrderGestureAction(actions.Channel1.Index);

    private static bool IsDiscreteActionType(Agent.ActionCodeType type) =>
        type != Agent.ActionCodeType.Other && type != Agent.ActionCodeType.Idle;

    internal static bool IsRangedSiegeUsage(string actionName)
    {
        return actionName?.StartsWith("act_usage_ballista_", StringComparison.Ordinal) == true
            || actionName?.StartsWith("act_usage_mangonel_", StringComparison.Ordinal) == true;
    }

    private static bool IsMountedGuardLocomotionChurn(
        bool heldMountedGuardUnchanged,
        bool actionChanged,
        int action,
        bool actionDiscrete,
        bool actionDefending,
        bool previousActionDefending,
        bool hasDefendingAction,
        int defendingAction)
    {
        if (!heldMountedGuardUnchanged || !actionChanged)
            return false;

        if (!actionDiscrete)
            return previousActionDefending;

        return actionDefending
            && !previousActionDefending
            && hasDefendingAction
            && action == defendingAction;
    }

    private static int GetGuardReactionChannel(
        Agent agent,
        AgentActionData.ActionChannels actionChannels,
        bool hadState,
        LocalAgentActionState state)
    {
        if (IsGuardReactionTransition(
                agent,
                actionChannels,
                channel: 1,
                hadState,
                state.Action1,
                state.Action1WasDefending))
        {
            return 1;
        }

        return IsGuardReactionTransition(
            agent,
            actionChannels,
            channel: 0,
            hadState,
            state.Action0,
            state.Action0WasDefending)
            ? 0
            : -1;
    }

    private static bool IsGuardReactionTransition(
        Agent agent,
        AgentActionData.ActionChannels actionChannels,
        int channel,
        bool hadState,
        int previousAction,
        bool previousActionWasDefending)
    {
        var action = actionChannels.ForChannel(channel);
        if (AgentActionData.IsGuardReactionAction(action.Type))
            return true;

        return hadState
            && previousActionWasDefending
            && action.Index >= 0
            && action.Index != previousAction
            && AgentActionData.IsDefendingParry(agent, channel, action.Type);
    }

    private static bool HasDefendStateChanged(
        Agent.MovementControlFlag previousFlags,
        Agent.MovementControlFlag currentFlags,
        Agent.GuardMode previousGuard,
        Agent.GuardMode currentGuard)
    {
        bool wasDefending =
            previousFlags != Agent.MovementControlFlag.None;
        bool isDefending =
            currentFlags != Agent.MovementControlFlag.None;
        if (wasDefending != isDefending)
            return true;

        if (!wasDefending
            || (AgentActionData.IsGuardMode(previousGuard)
                && AgentActionData.IsGuardMode(currentGuard)))
        {
            return false;
        }

        return previousFlags != currentFlags;
    }

    private Agent.GuardMode GetEffectiveGuardMode(
        Guid agentId,
        Agent agent,
        Agent.MovementControlFlag defendFlags,
        Agent.GuardMode actionGuardMode)
    {
        Agent.GuardMode guardMode = AgentActionData.GetEffectiveGuardMode(
            agent,
            defendFlags,
            actionGuardMode);
        if (agent.HasMount
            && AgentActionData.IsGuardMode(actionGuardMode)
            && _localAgentStates.TryGetValue(
                agentId,
                out LocalAgentActionState observedState)
            && observedState.HasObservation
            && AgentActionData.IsGuardMode(observedState.GuardMode))
        {
            Agent.GuardMode flagGuardMode =
                AgentActionData.GetGuardModeFromDefendFlags(defendFlags);
            if (AgentActionData.IsGuardMode(flagGuardMode)
                && flagGuardMode != actionGuardMode)
            {
                // Mounted input and native guard actions can update on different frames.
                // Follow the signal that changed, then retain it until the other catches up.
                Agent.GuardMode previousFlagGuardMode =
                    AgentActionData.GetGuardModeFromDefendFlags(
                        observedState.DefendFlags);
                bool actionDirectionChanged =
                    actionGuardMode != observedState.ActionGuardMode;
                bool flagDirectionChanged =
                    flagGuardMode != previousFlagGuardMode;
                if (actionDirectionChanged != flagDirectionChanged)
                {
                    return actionDirectionChanged
                        ? actionGuardMode
                        : flagGuardMode;
                }

                if (observedState.GuardMode == actionGuardMode
                    || observedState.GuardMode == flagGuardMode)
                {
                    return observedState.GuardMode;
                }
            }
        }

        if (agent.HasMount
            && defendFlags != Agent.MovementControlFlag.None
            && !AgentActionData.IsGuardMode(guardMode)
            && _localAgentStates.TryGetValue(
                agentId,
                out LocalAgentActionState state)
            && AgentActionData.IsGuardMode(state.GuardMode))
        {
            return state.GuardMode;
        }

        return guardMode;
    }

    private static Agent.GuardMode GetPlayerInputGuardMode(
        Agent agent,
        Agent.MovementControlFlag defendFlags,
        Agent.GuardMode actionGuardMode,
        Agent.GuardMode previousGuardMode)
    {
        if (defendFlags == Agent.MovementControlFlag.None)
            return Agent.GuardMode.None;

        Agent.GuardMode guardMode =
            AgentActionData.GetGuardModeFromDefendFlags(defendFlags);
        if (AgentActionData.IsGuardMode(guardMode))
            return guardMode;

        if (AgentActionData.IsGuardMode(actionGuardMode))
            return actionGuardMode;

        if (AgentActionData.IsGuardMode(agent.CurrentGuardMode))
            return agent.CurrentGuardMode;

        return AgentActionData.IsGuardMode(previousGuardMode)
            ? previousGuardMode
            : Agent.GuardMode.None;
    }

    private static void UpdateDefendingAction(
        AgentActionData.ActionChannel action,
        ref bool hasDefendingAction,
        ref int defendingAction)
    {
        if (AgentActionData.IsDefendingAction(action.Type))
        {
            hasDefendingAction = true;
            defendingAction = action.Index;
        }
        else if (IsDiscreteActionType(action.Type))
        {
            // A strike or reaction ended the retained episode. The next guard action must be sent.
            hasDefendingAction = false;
        }
    }

    internal static bool IsOrderGesture(string actionName)
    {
        if (actionName == null) return false;

        return actionName == "act_command"
            || actionName.StartsWith("act_command_", StringComparison.Ordinal)
            || actionName == "act_horse_command"
            || actionName.StartsWith("act_horse_command_", StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        messageBroker.Unsubscribe<BattleHostAssignmentApplied>(Handle_BattleHostAssigned);
        agentRegistry.AgentRemoved -= OnAgentRemoved;
        agentRegistry.AgentsCleared -= OnAgentsCleared;
        packetManager.RemovePacketHandler(this);
        remoteActionProcessor.Dispose();
        guardReactionHandler.Dispose();
        _localAgentStates.Clear();
    }
}
