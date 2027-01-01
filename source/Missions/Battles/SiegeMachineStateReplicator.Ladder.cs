using Common;
using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using Missions.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

public partial class SiegeMachineStateReplicator
{
    private const float LadderMotionSpeedEpsilon = 0.01f;
    private const float LadderCorrectionInterval = 1f;

    private readonly Dictionary<int, (SiegeLadderMotion Motion, float Time)> lastSentLadderMotions = new();
    // Ladder transitions and anchors awaiting registration or a matching grant, in arrival order.
    private readonly Dictionary<int, Queue<PendingLadderUpdate>> pendingLadderUpdates = new();
    private float ladderMotionTime;

    /// <summary>A transition or motion anchor waiting for registration or a matching authority grant.</summary>
    internal readonly record struct PendingLadderUpdate(NetworkSiegeMachineState State, NetworkSiegeLadderAnimationState Anchor)
    {
        public int HostEpoch => State?.HostEpoch ?? Anchor.HostEpoch;
        public int AuthorityRevision => State?.AuthorityRevision ?? Anchor.AuthorityRevision;
        // A state can have no sender id. Only anchor updates have an anchor to read.
        public string SenderControllerId => State != null ? State.SenderControllerId : Anchor.SenderControllerId;
    }

    private void ResetLadderReplication()
    {
        lastSentLadderMotions.Clear();
        pendingLadderUpdates.Clear();
        ladderMotionTime = 0f;
    }

    private void AdvanceLadderMotionClock(float dt) => ladderMotionTime += dt;

    private void Handle_LadderStateEntered(MessagePayload<SiegeLadderStateEntered> payload)
    {
        var ladder = payload.What.Ladder;
        if (CanBroadcastLadder(ladder))
            BroadcastMachineStateIfChanged(CaptureState(ladder, session.IsLocalHost, simulatedLocally: true));
    }

    private void Handle_LadderMotionChanged(MessagePayload<SiegeLadderMotionChanged> payload)
    {
        var ladder = payload.What.Ladder;
        if (CanBroadcastLadder(ladder))
            BroadcastLadderMotionIfDue(ladder);
    }

    private bool CanBroadcastLadder(SiegeLadder ladder)
    {
        if (Mission.Current == null) return false;
        RefreshMachineCache();
        int id = ladder.Id.Id;
        // A ladder from an old scene can have the same id as a newly registered ladder.
        if (!TryResolveMachine(id, out var machine) || machine != ladder) return false;

        return SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id)
            && TryGetMachineAuthority(id, out var controller, out _, out _) && controller == session.OwnControllerId;
    }

    private void BroadcastLadderMotionIfDue(SiegeLadder ladder)
    {
        int id = ladder.Id.Id;
        float now = ladderMotionTime;
        var motion = ladderPresentation.CaptureMotion(ladder);
        if (lastSentLadderMotions.TryGetValue(id, out var previous)
            && !ShouldSendLadderMotion(previous.Motion, motion, now - previous.Time)) return;

        network.SendAll(new NetworkSiegeLadderAnimationState(id, motion,
            GetSnapshotAuthorityEpoch(id), session.OwnControllerId, GetAuthorityRevision(id)));
        lastSentLadderMotions[id] = (motion, now);
    }

    internal static bool ShouldSendLadderMotion(SiegeLadderMotion previous, SiegeLadderMotion motion, float elapsed)
        => previous.AnimationState != motion.AnimationState
            || previous.AnimationIndex != motion.AnimationIndex
            || Math.Abs(previous.AnimationSpeed - motion.AnimationSpeed) >= LadderMotionSpeedEpsilon
            || (motion.AnimationState != (int)SiegeLadder.LadderAnimationState.Static
                && elapsed >= LadderCorrectionInterval);

    private void Handle_NetworkLadderAnimationState(MessagePayload<NetworkSiegeLadderAnimationState> payload)
    {
        var obj = payload.What;

        GameThread.RunSafe(() =>
        {
            if (Mission.Current == null) return;
            if (DropStaleHostEpoch(obj.HostEpoch, nameof(NetworkSiegeLadderAnimationState))) return;

            RefreshMachineCache();
            QueueLadderUpdate(obj.LadderId, new PendingLadderUpdate(State: null, Anchor: obj));
        });
    }

    private void QueueLadderUpdate(int ladderId, PendingLadderUpdate update)
    {
        if (!pendingLadderUpdates.TryGetValue(ladderId, out var queue))
        {
            queue = new Queue<PendingLadderUpdate>();
            pendingLadderUpdates.Add(ladderId, queue);
        }
        queue.Enqueue(update);
        TryResolveMachine(ladderId, out var machine);
        DrainLadderUpdates(ladderId, machine);
    }

    // The machine is null until it registers.
    private void DrainLadderUpdates(int id, UsableMachine machine)
    {
        if (machine != null && machine is not SiegeLadder)
        {
            // An id can resolve after registration to an object with no ladder presentation.
            pendingLadderUpdates.Remove(id);
            return;
        }

        var queue = pendingLadderUpdates[id];
        var ladder = machine as SiegeLadder;
        bool waitingForPose = pendingMachineHandoffs.ContainsKey(id);
        // Keep waiting updates in arrival order until registration, authority and the handoff pose are ready.
        for (int remaining = queue.Count; remaining > 0; remaining--)
        {
            var update = queue.Dequeue();
            if (DropStaleHostEpoch(update.HostEpoch, nameof(PendingLadderUpdate))) continue;
            var authority = ClassifySnapshotAuthority(id, update.HostEpoch, update.AuthorityRevision, update.SenderControllerId);
            if (authority == SnapshotAuthority.Drop) continue;
            if (authority == SnapshotAuthority.Buffer || ladder == null || waitingForPose)
            {
                queue.Enqueue(update);
                continue;
            }

            ApplyWithCaptureSuppressedOrLog(ladder, () => ApplyLadderUpdate(ladder, update));
        }
        if (queue.Count == 0) pendingLadderUpdates.Remove(id);
    }

    private void ApplyLadderUpdate(SiegeLadder ladder, PendingLadderUpdate update)
    {
        if (update.State != null)
            Apply(ladder, ReconcilePendingMachineStateForLiveApply(update.State));

        if (SiegeMissionAuthorityGate.IsMachineSimulatedLocally(ladder.Id.Id)) return;
        if (update.State?.LadderPose is { } pose) ladderPresentation.InstallPose(ladder, pose);
        if (update.Anchor != null) ladderPresentation.CorrectMotion(ladder, update.Anchor.Motion);
    }

    private void DrainPendingLadderUpdates()
    {
        if (pendingLadderUpdates.Count == 0) return;
        foreach (int id in new List<int>(pendingLadderUpdates.Keys))
        {
            machinesById.TryGetValue(id, out var machine);
            DrainLadderUpdates(id, machine);
        }
    }

    private static void ApplyLadderState(SiegeLadder ladder, SiegeLadder.LadderState targetState)
    {
        if (ladder.State == targetState) return;

        // Poll snapshots can skip vanilla's synchronous transition states that start or finish animations.
        foreach (var transitionState in GetLadderTransitionStates(ladder.State, targetState))
        {
            ladder.State = transitionState;
        }
        ladder.State = targetState;
    }

    internal static IEnumerable<SiegeLadder.LadderState> GetLadderTransitionStates(
        SiegeLadder.LadderState currentState,
        SiegeLadder.LadderState targetState)
    {
        if (targetState == SiegeLadder.LadderState.BeingRaised)
        {
            if (currentState == SiegeLadder.LadderState.OnLand
                || currentState == SiegeLadder.LadderState.FallToLand)
            {
                yield return SiegeLadder.LadderState.BeingRaisedStartFromGround;
            }
            else if (currentState == SiegeLadder.LadderState.OnWall
                || currentState == SiegeLadder.LadderState.FallToWall)
            {
                yield return SiegeLadder.LadderState.BeingPushedBackStartFromWall;
                yield return SiegeLadder.LadderState.BeingPushedBack;
                yield return SiegeLadder.LadderState.BeingPushedBackStopped;
            }
            else if (currentState == SiegeLadder.LadderState.BeingPushedBack
                || currentState == SiegeLadder.LadderState.BeingPushedBackStartFromWall)
            {
                yield return SiegeLadder.LadderState.BeingPushedBackStopped;
            }
        }
        else if (targetState == SiegeLadder.LadderState.BeingPushedBack)
        {
            if (currentState == SiegeLadder.LadderState.OnWall
                || currentState == SiegeLadder.LadderState.FallToWall)
            {
                yield return SiegeLadder.LadderState.BeingPushedBackStartFromWall;
            }
            else if (currentState == SiegeLadder.LadderState.OnLand
                || currentState == SiegeLadder.LadderState.FallToLand)
            {
                yield return SiegeLadder.LadderState.BeingRaisedStartFromGround;
                yield return SiegeLadder.LadderState.BeingRaised;
                yield return SiegeLadder.LadderState.BeingRaisedStopped;
            }
            else if (currentState == SiegeLadder.LadderState.BeingRaised
                || currentState == SiegeLadder.LadderState.BeingRaisedStartFromGround)
            {
                yield return SiegeLadder.LadderState.BeingRaisedStopped;
            }
        }
        else if (targetState == SiegeLadder.LadderState.OnWall
            && currentState != SiegeLadder.LadderState.FallToWall)
        {
            yield return SiegeLadder.LadderState.FallToWall;
        }
        else if (targetState == SiegeLadder.LadderState.OnLand
            && currentState != SiegeLadder.LadderState.FallToLand)
        {
            yield return SiegeLadder.LadderState.FallToLand;
        }
    }
}
