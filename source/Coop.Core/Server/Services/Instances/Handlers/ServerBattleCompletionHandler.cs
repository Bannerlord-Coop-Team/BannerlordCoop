using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents.Messages;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace Coop.Core.Server.Services.Instances.Handlers;

/// <summary>Concludes a shared battle once every current mission member reports the host's result, and ends one that
/// emptied without a result after its side leader's finalize was refused. A battle's mission claim ends when nobody is in
/// the mission or loading into it (BR-003, BR-017).</summary>
public class ServerBattleCompletionHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServerBattleCompletionHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IMissionManager missionManager;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IBattleHostRegistry hostRegistry;
    private readonly IBattleCompletionTracker completionTracker;
    private readonly IBattleTroopReserveBuilder reserveBuilder;
    private readonly IStalledMapEventResolver stalledMapEventResolver;
    private readonly IServerMapEventFinalizer mapEventFinalizer;
    private readonly object pendingJoinersGate = new object();
    private readonly Dictionary<string, Dictionary<Guid, PendingJoin>> pendingJoiners = new();
    private readonly Dictionary<string, DateTime> conclusionRetries = new();
    // When each kept host's battle stops waiting for members that never match its report (Q7).
    private readonly Dictionary<string, DateTime> keptHostDeadlines = new();
    private const int MaxRefusedFinalizeAttempts = 5;

    internal TimeSpan JoinReservationTimeout { get; set; } = TimeSpan.FromMinutes(2);
    internal TimeSpan ConclusionRetryDelay { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>How long a kept host's battle waits for its remaining members before its report concludes it alone.</summary>
    internal TimeSpan KeptHostReportTimeout { get; set; } = TimeSpan.FromMinutes(2);

    public ServerBattleCompletionHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IMissionManager missionManager,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IBattleHostRegistry hostRegistry,
        IBattleCompletionTracker completionTracker,
        IBattleTroopReserveBuilder reserveBuilder,
        IStalledMapEventResolver stalledMapEventResolver,
        IServerMapEventFinalizer mapEventFinalizer)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.missionManager = missionManager;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.hostRegistry = hostRegistry;
        this.completionTracker = completionTracker;
        this.reserveBuilder = reserveBuilder;
        this.stalledMapEventResolver = stalledMapEventResolver;
        this.mapEventFinalizer = mapEventFinalizer;

        messageBroker.Subscribe<NetworkBattleResultReady>(Handle_NetworkBattleResultReady);
        messageBroker.Subscribe<MissionMemberDeparted>(Handle_MissionMemberDeparted);
        messageBroker.Subscribe<BattleHostAssignmentChanged>(Handle_BattleHostAssignmentChanged);
        messageBroker.Subscribe<BattleJoinAccepted>(Handle_BattleJoinAccepted);
        messageBroker.Subscribe<BattleJoinCancelled>(Handle_BattleJoinCancelled);
        messageBroker.Subscribe<NetworkFieldBattleOpenRefused>(Handle_NetworkFieldBattleOpenRefused);
        messageBroker.Subscribe<MissionMemberEntered>(Handle_MissionMemberEntered);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Subscribe<BattleStateChangeProcessed>(Handle_BattleStateChangeProcessed);
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
        messageBroker.Subscribe<SiegeKeepStageOpened>(Handle_SiegeKeepStageOpened);
        messageBroker.Subscribe<SideLeaderFinalizeRefused>(Handle_SideLeaderFinalizeRefused);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkBattleResultReady>(Handle_NetworkBattleResultReady);
        messageBroker.Unsubscribe<MissionMemberDeparted>(Handle_MissionMemberDeparted);
        messageBroker.Unsubscribe<BattleHostAssignmentChanged>(Handle_BattleHostAssignmentChanged);
        messageBroker.Unsubscribe<BattleJoinAccepted>(Handle_BattleJoinAccepted);
        messageBroker.Unsubscribe<BattleJoinCancelled>(Handle_BattleJoinCancelled);
        messageBroker.Unsubscribe<NetworkFieldBattleOpenRefused>(Handle_NetworkFieldBattleOpenRefused);
        messageBroker.Unsubscribe<MissionMemberEntered>(Handle_MissionMemberEntered);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Unsubscribe<BattleStateChangeProcessed>(Handle_BattleStateChangeProcessed);
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
        messageBroker.Unsubscribe<SiegeKeepStageOpened>(Handle_SiegeKeepStageOpened);
        messageBroker.Unsubscribe<SideLeaderFinalizeRefused>(Handle_SideLeaderFinalizeRefused);
    }

    private void Handle_NetworkBattleResultReady(MessagePayload<NetworkBattleResultReady> payload)
    {
        if (payload.Who is not NetPeer peer || !playerManager.TryGetPlayer(peer, out var player))
        {
            Logger.Warning("Ignoring battle result report for {Instance}: sender has no registered player",
                payload.What.InstanceId);
            return;
        }

        var controllerId = player.ControllerId;
        var result = payload.What;
        RunSerialized(() => TryRecordBattleResult(controllerId, result));
    }

    private void TryRecordBattleResult(string controllerId, NetworkBattleResultReady result)
    {
        lock (pendingJoinersGate)
        {
            var instanceId = result.InstanceId;
            if (!missionManager.TryGetControllers(instanceId, out var currentMembers))
            {
                Logger.Information("Ignoring battle result report from {Controller} for inactive instance {Instance}",
                    controllerId, instanceId);
                return;
            }

            if (!hostRegistry.TryGet(instanceId, out var assignment))
                return;

            if (!IsSupportedBattleResult(instanceId, result.BattleState))
                return;

            bool canConclude = !HasPendingJoiners(instanceId);
            bool isCurrentHostResult =
                currentMembers.Contains(controllerId) &&
                controllerId == assignment.HostControllerId &&
                result.HostEpoch == assignment.Epoch;

            bool concluded = completionTracker.TryRecordResult(
                    instanceId,
                    controllerId,
                    result.BattleState,
                    result.HostEpoch,
                    currentMembers,
                    assignment.HostControllerId,
                    assignment.Epoch,
                    out var concludedState,
                    canConclude,
                    hostKept: assignment.KeptAfterResult);

            if (isCurrentHostResult)
                messageBroker.Publish(this, new BattleResolvedStateRecorded(instanceId, result.BattleState));

            if (!concluded)
                return;

            if (!missionManager.TryBeginActiveInstanceConclusion(instanceId, currentMembers))
                return;

            PublishConclusion(instanceId, currentMembers.Count, concludedState, assignment.Epoch);
        }
    }

    private bool IsSupportedBattleResult(string instanceId, BattleState battleState)
    {
        if (battleState == BattleState.AttackerVictory || battleState == BattleState.DefenderVictory)
            return true;

        return battleState == BattleState.DefenderPullBack
            && objectManager.TryGetObject<MapEvent>(instanceId, out var mapEvent)
            && mapEvent.BattleState == BattleState.None
            && mapEvent.ConcludesPullBackOnServer();
    }

    private void Handle_MissionMemberDeparted(MessagePayload<MissionMemberDeparted> payload)
    {
        var departure = payload.What;
        RunSerialized(() =>
        {
            RemovePendingJoiner(departure.InstanceId, departure.ControllerId, Guid.Empty);
            completionTracker.MemberDeparted(departure.InstanceId, departure.ControllerId);
            RecheckBattle(departure.InstanceId);
        });
    }

    private void Handle_BattleHostAssignmentChanged(MessagePayload<BattleHostAssignmentChanged> payload)
    {
        var mapEventId = payload.What.MapEventId;
        RunSerialized(() =>
        {
            if (hostRegistry.TryGet(mapEventId, out var assignment))
            {
                completionTracker.HostAssigned(
                    mapEventId,
                    assignment.HostControllerId,
                    assignment.Epoch);
                if (assignment.KeptAfterResult && !keptHostDeadlines.ContainsKey(mapEventId))
                    keptHostDeadlines[mapEventId] = DateTime.UtcNow + KeptHostReportTimeout;
            }

            RecheckBattle(mapEventId);
        });
    }

    // Every change that can leave the mission empty or settle the battle ends here.
    private void RecheckBattle(string instanceId)
    {
        ReleaseVacatedMission(instanceId);
        TryConcludeReportedBattle(instanceId);
    }

    // The claim doesn't wait for a player who only joined the battle, but the conclusion does.
    private void ReleaseVacatedMission(string instanceId)
    {
        if (!missionManager.TryGetControllers(instanceId, out _) && !HasLoadingJoiners(instanceId))
            messageBroker.Publish(this, new BattleMissionVacated(instanceId));
    }

    // Concludes the battle once its reports agree, or ends an emptied one whose side leader's finalize was refused,
    // holding both while an accepted join has not entered yet.
    private void TryConcludeReportedBattle(string instanceId)
    {
        lock (pendingJoinersGate)
        {
            bool hasPendingJoiners = HasPendingJoiners(instanceId);
            if (!missionManager.TryGetControllers(instanceId, out var currentMembers))
            {
                if (hasPendingJoiners)
                    return;

                if (!TryConcludeAbandonedBattle(instanceId))
                    ApplyRefusedFinalize(instanceId);

                return;
            }

            if (!hostRegistry.TryGet(instanceId, out var assignment))
                return;

            if (!completionTracker.TryReconcile(
                    instanceId,
                    currentMembers,
                    assignment.HostControllerId,
                    assignment.Epoch,
                    out var concludedState,
                    !hasPendingJoiners,
                    hostKept: assignment.KeptAfterResult))
            {
                return;
            }

            if (!missionManager.TryBeginActiveInstanceConclusion(instanceId, currentMembers))
                return;

            PublishConclusion(instanceId, currentMembers.Count, concludedState, assignment.Epoch);
        }
    }

    // Concludes an emptied battle from its retained reports; false only when they hold no result to conclude from.
    private bool TryConcludeAbandonedBattle(string instanceId)
    {
        if (!completionTracker.TryConcludeAbandoned(
                instanceId,
                out var abandonedState,
                out var abandonedEpoch,
                out var abandonedMemberCount))
        {
            return false;
        }

        if (missionManager.TryBeginEmptyInstanceConclusion(instanceId))
        {
            hostRegistry.Remove(instanceId);
            PublishConclusion(instanceId, abandonedMemberCount, abandonedState, abandonedEpoch);
        }

        return true;
    }

    // The side leader's client does not repeat a refused finalize when the mission empties (BR-017).
    private void ApplyRefusedFinalize(string instanceId)
    {
        if (!completionTracker.CanApplyRefusedFinalize(instanceId))
            return;

        if (!objectManager.TryGetObjectWithLogging<MapEvent>(instanceId, out var mapEvent))
            return;

        // A simulation owning the battle holds the refusal back. A disconnect or hostile-action cancel leaves no one to
        // check again, so the conclusion retry does.
        if (stalledMapEventResolver.IsBattleModeBusy(mapEvent))
        {
            conclusionRetries[instanceId] = DateTime.UtcNow + ConclusionRetryDelay;
            return;
        }

        // Only this fence keeps a stalled joiner from entering late. If another conclusion holds it, the refusal stays
        // recorded, and that conclusion's rollback queues the retry that applies it.
        if (!missionManager.TryBeginEmptyInstanceConclusion(instanceId))
        {
            Logger.Debug("Not applying the refused finalize of emptied battle {Instance} yet: a conclusion holds the fence",
                instanceId);
            return;
        }

        // A finalize that succeeds clears the count with the rest of the battle's state.
        int attempts = completionTracker.RecordRefusedFinalizeAttempt(instanceId);
        var level = attempts == 1 ? LogEventLevel.Warning : LogEventLevel.Debug;
        Logger.Write(level, "Finalizing emptied battle {Instance} without a result: its side leader's finalize was refused",
            instanceId);
        bool finalized = mapEventFinalizer.TryFinalize(mapEvent);
        if (finalized)
        {
            // MapEventFinalized is not always published, so this may be the battle's only cleanup.
            ForgetConclusionState(instanceId);
        }
        else
        {
            ScheduleRefusedFinalizeRetry(instanceId, attempts, level);
        }
        missionManager.CompleteInstanceConclusion(instanceId, succeeded: finalized);
    }

    private void Handle_SideLeaderFinalizeRefused(MessagePayload<SideLeaderFinalizeRefused> payload)
    {
        var refusal = payload.What;
        var mapEventId = refusal.MapEventId;
        RunSerialized(() =>
        {
            completionTracker.RecordRefusedFinalize(mapEventId, refusal.ArrivedAt);
            // A refusal recorded for an already empty mission gets no later departure to apply it.
            RecheckBattle(mapEventId);
        });
    }

    private bool HasPendingJoiners(string instanceId)
    {
        lock (pendingJoinersGate)
            return pendingJoiners.TryGetValue(instanceId, out var joiners) && joiners.Count > 0;
    }

    // A player who joined the battle but still stands in the encounter menu is pending without loading.
    private bool HasLoadingJoiners(string instanceId)
    {
        lock (pendingJoinersGate)
        {
            return pendingJoiners.TryGetValue(instanceId, out var joiners) &&
                joiners.Values.Any(joiner => joiner.EntersMission);
        }
    }

    private void Handle_BattleJoinAccepted(MessagePayload<BattleJoinAccepted> payload)
    {
        if (payload.Who is not NetPeer peer)
            return;

        var reservation = payload.What;
        RunSerialized(() =>
        {
            lock (pendingJoinersGate)
            {
                if (missionManager.TryGetControllers(reservation.InstanceId, out var members) &&
                    members.Contains(reservation.ControllerId))
                {
                    return;
                }

                if (!pendingJoiners.TryGetValue(reservation.InstanceId, out var joiners))
                {
                    joiners = new Dictionary<Guid, PendingJoin>();
                    pendingJoiners[reservation.InstanceId] = joiners;
                }

                joiners[reservation.ReservationId] = new PendingJoin(
                    reservation.ControllerId,
                    peer,
                    DateTime.UtcNow + JoinReservationTimeout,
                    reservation.EntersMission);
            }
        });
    }

    private void Handle_BattleJoinCancelled(MessagePayload<BattleJoinCancelled> payload)
    {
        var cancellation = payload.What;
        RunSerialized(() =>
        {
            RemovePendingJoiner(
                cancellation.InstanceId,
                cancellation.ControllerId,
                cancellation.ReservationId);
            RecheckBattle(cancellation.InstanceId);
        });
    }

    // A client that refused to open the field battle will not enter it, so its join no longer holds the conclusion.
    private void Handle_NetworkFieldBattleOpenRefused(MessagePayload<NetworkFieldBattleOpenRefused> payload)
    {
        var mapEventId = payload.What.MapEventId;
        if (payload.Who is not NetPeer peer || !playerManager.TryGetCurrentController(peer, out var controllerId))
        {
            Logger.Warning("Ignoring refused field battle open for {Instance}: sender is not a current player", mapEventId);
            return;
        }

        RunSerialized(() =>
        {
            int released = RemoveRefusedReservations(mapEventId, controllerId, peer);
            if (released == 0)
            {
                // The reservation already expired or the player entered, so there is nothing left to release.
                Logger.Information("Refused field battle open from {Controller} for {Instance} had no pending join to release",
                    controllerId, mapEventId);
                return;
            }

            Logger.Information("Released {Count} pending join(s) for {Controller} in {Instance}: the client refused to open the field battle",
                released, controllerId, mapEventId);
            RecheckBattle(mapEventId);
        });
    }

    private void Handle_MissionMemberEntered(MessagePayload<MissionMemberEntered> payload)
    {
        var entry = payload.What;
        RunSerialized(() =>
        {
            // Only battles get a refused finalize; nothing would clear a non-battle instance's start once it ends.
            long? missionStartedAt = entry.IsFirstMember && objectManager.TryGetObject<MapEvent>(entry.InstanceId, out _)
                ? Stopwatch.GetTimestamp()
                : (long?)null;
            completionTracker.ResetMember(entry.InstanceId, entry.ControllerId, entry.IsFirstMember, missionStartedAt);
            // A new instance of the map event must not inherit the kept-host deadline of the one that emptied.
            if (entry.IsFirstMember)
                keptHostDeadlines.Remove(entry.InstanceId);
            RemovePendingJoiner(entry.InstanceId, entry.ControllerId, Guid.Empty);
            // Keep campaign objects alive until the entrant's loaded mission reports its own result.
        });
    }

    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        var peer = payload.What.PlayerId;
        RunSerialized(() =>
        {
            List<string> changedInstances = new List<string>();
            lock (pendingJoinersGate)
            {
                foreach (var entry in pendingJoiners)
                {
                    var disconnected = entry.Value
                        .Where(joiner => ReferenceEquals(joiner.Value.Peer, peer))
                        .Select(joiner => joiner.Key)
                        .ToList();
                    foreach (var reservationId in disconnected)
                        entry.Value.Remove(reservationId);
                    if (disconnected.Count > 0)
                        changedInstances.Add(entry.Key);
                }

                RemoveEmptyPendingInstances();
            }

            foreach (var instanceId in changedInstances)
                RecheckBattle(instanceId);
        });
    }

    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload)
    {
        var mapEvent = payload.What.MapEvent;
        RunSerialized(() =>
        {
            if (!objectManager.TryGetId(mapEvent, out var mapEventId))
                return;

            var joinerPeers = new List<NetPeer>();
            lock (pendingJoinersGate)
            {
                if (pendingJoiners.TryGetValue(mapEventId, out var joiners))
                    joinerPeers.AddRange(joiners.Values.Select(joiner => joiner.Peer));
            }
            ForgetConclusionState(mapEventId);
            // Membership only changes on the game thread, so the members read here are the ones the fence checks.
            bool hasMembers = missionManager.TryGetControllers(mapEventId, out var members);
            bool hasPlayersToSendOut = hasMembers || joinerPeers.Count > 0;
            if (TryFenceFinalizedBattle(mapEventId, hasMembers, members) && hasPlayersToSendOut)
                EndMissionsOfFinalizedBattle(mapEvent, mapEventId, members, joinerPeers);
        });
    }

    // Refuses late results and entries of a finalized battle. False when our own conclusion finalized it, because that
    // already holds the fence. A battle with nobody left is fenced too, because a player whose join ran out can still try
    // to enter it. Those records don't leak: ConclusionRetention expires them and MaxConcludedInstances caps them.
    private bool TryFenceFinalizedBattle(string mapEventId, bool hasMembers, IReadOnlyCollection<string> members)
    {
        bool fenced = hasMembers
            ? missionManager.TryBeginActiveInstanceConclusion(mapEventId, members)
            : missionManager.TryBeginEmptyInstanceConclusion(mapEventId);
        if (!fenced)
        {
            Logger.Debug("Battle {Instance} was finalized while its conclusion held the fence; its missions end with that result",
                mapEventId);
            return false;
        }

        missionManager.CompleteInstanceConclusion(mapEventId, succeeded: true);
        return true;
    }

    // Something other than our own conclusion (peace, say) finalized the battle while players were in or joining its mission.
    private void EndMissionsOfFinalizedBattle(MapEvent mapEvent, string mapEventId, IReadOnlyCollection<string> members,
        List<NetPeer> joinerPeers)
    {
        // The members' later departures find no host to migrate.
        hostRegistry.Remove(mapEventId);
        reserveBuilder.ForgetMapEvent(mapEvent);
        Logger.Warning("Battle {Instance} was finalized with {Members} player(s) in its mission and {Joiners} joining; ending their missions",
            mapEventId, members.Count, joinerPeers.Count);
        foreach (var controllerId in members)
        {
            if (playerManager.TryGetPeer(controllerId, out var peer))
                joinerPeers.Add(peer);
        }

        foreach (var peer in joinerPeers.Distinct())
            network.Send(peer, new NetworkEndBattleMission(mapEventId));
    }

    private void Handle_BattleStateChangeProcessed(MessagePayload<BattleStateChangeProcessed> payload)
    {
        var result = payload.What;
        RunSerialized(() =>
        {
            if (!missionManager.CompleteInstanceConclusion(result.MapEventId, result.Applied))
            {
                // The claim is gone. Only a claim that timed out is recovered here; anything else is a
                // stale result and stays ignored.
                if (missionManager.TryTakeExpiredConclusion(result.MapEventId))
                    RecoverStalledConclusion(result.MapEventId, DateTime.UtcNow);

                return;
            }

            if (!result.Applied)
            {
                RecoverStalledConclusion(result.MapEventId, DateTime.UtcNow + ConclusionRetryDelay);
                return;
            }

            ForgetWaits(result.MapEventId);
        });
    }

    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload)
    {
        RunSerialized(() =>
        {
            var now = DateTime.UtcNow;
            var changedInstances = new HashSet<string>();
            lock (pendingJoinersGate)
            {
                foreach (var entry in pendingJoiners)
                {
                    var expired = entry.Value
                        .Where(joiner => now >= joiner.Value.ExpiresUtc)
                        .Select(joiner => joiner.Key)
                        .ToList();
                    foreach (var reservationId in expired)
                    {
                        var controllerId = entry.Value[reservationId].ControllerId;
                        entry.Value.Remove(reservationId);
                        Logger.Warning("Battle join reservation for {Controller} in {Instance} expired after {Timeout}",
                            controllerId, entry.Key, JoinReservationTimeout);
                    }

                    if (expired.Count > 0)
                        changedInstances.Add(entry.Key);
                }

                RemoveEmptyPendingInstances();
            }

            foreach (var instanceId in changedInstances)
                RecheckBattle(instanceId);

            ExpireKeptHostDeadlines(now);

            foreach (var instanceId in missionManager.TakeExpiredConclusions())
                RecoverStalledConclusion(instanceId, now);

            var dueRetries = conclusionRetries
                .Where(entry => now >= entry.Value)
                .Select(entry => entry.Key)
                .ToList();
            foreach (var instanceId in dueRetries)
            {
                conclusionRetries.Remove(instanceId);
                RecheckBattle(instanceId);
            }
        });
    }

    // A kept host never answers again, so a member that stays without matching its report would hold the battle open:
    // past the deadline the host's report concludes it alone (Q7), still behind any pending joiner.
    private void ExpireKeptHostDeadlines(DateTime now)
    {
        var expired = keptHostDeadlines.Where(entry => now >= entry.Value).Select(entry => entry.Key).ToList();
        foreach (var instanceId in expired)
        {
            keptHostDeadlines.Remove(instanceId);
            Logger.Warning("Battle {Instance} concludes with its kept host's report: its remaining members did not match it within {Timeout}",
                instanceId, KeptHostReportTimeout);
            completionTracker.StopWaitingForMembers(instanceId);
            RecheckBattle(instanceId);
        }
    }

    private void RecoverStalledConclusion(string mapEventId, DateTime retryDueUtc)
    {
        if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent) ||
            mapEvent.IsFinalized ||
            mapEvent.BattleState == BattleState.AttackerVictory ||
            mapEvent.BattleState == BattleState.DefenderVictory)
        {
            ForgetConclusionState(mapEventId);
            Logger.Warning("Battle conclusion for {Instance} was not applied because the map event is no longer active",
                mapEventId);
            return;
        }

        conclusionRetries[mapEventId] = retryDueUtc;
        Logger.Warning("Battle conclusion for {Instance} was not applied; reopening it for retry", mapEventId);
    }

    // Past the cap only a later battle event tries again, and this method logs and queues nothing more.
    private void ScheduleRefusedFinalizeRetry(string instanceId, int attempts, LogEventLevel level)
    {
        // Another battle event can reach the cap while a retry is still queued.
        conclusionRetries.Remove(instanceId);
        if (attempts > MaxRefusedFinalizeAttempts)
            return;

        if (attempts == MaxRefusedFinalizeAttempts)
        {
            Logger.Warning("Emptied battle {Instance} is still open after {Attempts} attempts to apply its refused " +
                "finalize; no longer retrying it", instanceId, attempts);
            return;
        }

        Logger.Write(level, "Emptied battle {Instance} is still open after its refused finalize; retrying it", instanceId);
        conclusionRetries[instanceId] = DateTime.UtcNow + ConclusionRetryDelay;
    }

    private void RemovePendingJoiner(string instanceId, string controllerId, Guid reservationId)
    {
        lock (pendingJoinersGate)
        {
            if (!pendingJoiners.TryGetValue(instanceId, out var joiners))
                return;

            if (reservationId != Guid.Empty)
            {
                if (joiners.TryGetValue(reservationId, out var reservation) &&
                    reservation.ControllerId == controllerId)
                {
                    joiners.Remove(reservationId);
                }
            }
            else
            {
                var controllerReservations = joiners
                    .Where(entry => entry.Value.ControllerId == controllerId)
                    .Select(entry => entry.Key)
                    .ToList();
                foreach (var controllerReservationId in controllerReservations)
                    joiners.Remove(controllerReservationId);
            }

            if (joiners.Count == 0)
                pendingJoiners.Remove(instanceId);
        }
    }

    // Only reservations made through the sending peer, so a refusal never releases a join another connection holds.
    // Each start the client can't open sends its own refusal, so only the oldest one goes: a newer start may still load.
    private int RemoveRefusedReservations(string instanceId, string controllerId, NetPeer peer)
    {
        lock (pendingJoinersGate)
        {
            if (!pendingJoiners.TryGetValue(instanceId, out var joiners))
                return 0;

            var ownJoins = joiners
                .Where(entry => entry.Value.ControllerId == controllerId && ReferenceEquals(entry.Value.Peer, peer))
                .OrderBy(entry => entry.Value.ExpiresUtc)
                .ToList();
            var refused = ownJoins.Where(entry => !entry.Value.EntersMission)
                .Concat(ownJoins.Where(entry => entry.Value.EntersMission).Take(1))
                .ToList();
            foreach (var join in refused)
                joiners.Remove(join.Key);

            if (joiners.Count == 0)
                pendingJoiners.Remove(instanceId);

            return refused.Count;
        }
    }

    private void RemoveEmptyPendingInstances()
    {
        var emptyInstances = pendingJoiners
            .Where(entry => entry.Value.Count == 0)
            .Select(entry => entry.Key)
            .ToList();
        foreach (var instanceId in emptyInstances)
            pendingJoiners.Remove(instanceId);
    }

    private void PublishConclusion(string instanceId, int memberCount, BattleState concludedState, int hostEpoch)
    {
        Logger.Information("All {Count} mission member(s) reconciled {State} for battle {Instance}; concluding at host epoch {Epoch}",
            memberCount, concludedState, instanceId, hostEpoch);
        if (concludedState == BattleState.DefenderPullBack)
        {
            // Branch on what can't change between attempts: a retried keep has already moved the siege into the hall.
            if (objectManager.TryGetObject<MapEvent>(instanceId, out var mapEvent) && mapEvent.IsSiegeAmbush)
                messageBroker.Publish(this, new AuthoritativeSiegeAmbushCompletionRequested(instanceId));
            else
                messageBroker.Publish(this, new AuthoritativeSiegeKeepRequested(instanceId, hostEpoch));
            return;
        }

        messageBroker.Publish(this, new AuthoritativeBattleConclusionRequested(instanceId, concludedState, hostEpoch));
    }

    // The walls instance isnt recorded as concluded, otherwise the keep mission on the same map event id gets
    // refused. The walls host and reports are dropped too.
    private void Handle_SiegeKeepStageOpened(MessagePayload<SiegeKeepStageOpened> payload)
    {
        var result = payload.What;
        var mapEventId = result.MapEventId;
        RunSerialized(() =>
        {
            if (!result.Opened)
            {
                // Nobody can lead the keep, so the walls end the way an AI-led assault does.
                Logger.Information("Keep stage for {Instance} did not open; concluding the walls as an attacker victory",
                    mapEventId);
                messageBroker.Publish(this, new AuthoritativeBattleConclusionRequested(
                    mapEventId, BattleState.AttackerVictory, result.HostEpoch));
                return;
            }

            if (!missionManager.ReleaseInstanceForNextStage(mapEventId))
            {
                // A stalled walls conclusion already rolled back, so its recovery must not retry the walls under the keep.
                missionManager.TryTakeExpiredConclusion(mapEventId);
                Logger.Warning("Walls conclusion for {Instance} was no longer concluding when its keep opened", mapEventId);
            }
            hostRegistry.Remove(mapEventId);
            ForgetConclusionState(mapEventId);
        });
    }

    // Everything held for one battle's conclusion: what it waits for and its reports.
    private void ForgetConclusionState(string mapEventId)
    {
        ForgetWaits(mapEventId);
        completionTracker.Clear(mapEventId);
    }

    private void ForgetWaits(string mapEventId)
    {
        conclusionRetries.Remove(mapEventId);
        keptHostDeadlines.Remove(mapEventId);
        lock (pendingJoinersGate)
            pendingJoiners.Remove(mapEventId);
    }

    // Keep membership signals, host changes, and result decisions on one FIFO queue.
    private static void RunSerialized(Action action, [CallerMemberName] string context = null)
        => GameThread.RunSafe(action, context: context);

    // An accepted join whose player hasn't entered the mission yet. One who only joined the battle still stands in the
    // encounter menu and isn't loading into it.
    private record struct PendingJoin(string ControllerId, NetPeer Peer, DateTime ExpiresUtc, bool EntersMission);
}
