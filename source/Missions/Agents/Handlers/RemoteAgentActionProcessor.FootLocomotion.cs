using Common.Util;
using Missions.Agents.Packets;
#if DEBUG
using Missions.Diagnostics;
#endif
using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public partial class RemoteAgentActionProcessor
{
    private const int MaxFootReleaseAttempts = 3;
    private readonly HashSet<Guid> _pendingFootReleaseAgentIds = new HashSet<Guid>();

    /// <summary>The clip installed on one channel and the remaining attempts to return it to movement.</summary>
    internal struct ActionOverride
    {
        private int attemptsRemaining;
        public int? Index { get; }
        public bool IsGuardPresentation { get; }
        public bool IsReleasing => attemptsRemaining > 0;

        public ActionOverride(int index, bool isGuardPresentation)
        {
            Index = index >= 0 ? index : (int?)null;
            IsGuardPresentation = Index.HasValue && isGuardPresentation;
            attemptsRemaining = 0;
        }

        public void CancelRelease() => attemptsRemaining = 0;

        public bool TryStartRelease()
        {
            if (!Index.HasValue || IsReleasing) return false;

            attemptsRemaining = MaxFootReleaseAttempts;
            return true;
        }

        // Report exhaustion once. A later snapshot can request another release of the same clip.
        public bool RecordResult(bool cleared)
        {
            if (cleared)
            {
                this = default;
                return false;
            }

            if (!IsReleasing) return false;
            attemptsRemaining--;
            return attemptsRemaining == 0;
        }
    }

    private enum FootRelease
    {
        None,
        Started,
        Pending,
    }

    private static (FootRelease Channel0, FootRelease Channel1) StartFootChannelReleases(
        RemoteAction action, RemoteAgentActionState state, RemoteActionSequence? previousSequence)
    {
        // A settled guard omitted by the same owner leaves a pending attack release intact.
        int omittedGuardChannel = -1;
        if (action.Data.HasFootState && action.Data.UsesNativeGuardPose
            && previousSequence is RemoteActionSequence previous && previous.HasSameAuthority(action))
        {
            omittedGuardChannel = action.Data.GuardActionChannel;
        }

        FootRelease StartChannel(int channel)
        {
            ref ActionOverride installed = ref state.OverrideOn(channel);
            if (channel != omittedGuardChannel)
            {
                if (!action.Data.ShouldReleaseFootChannel(channel))
                    installed.CancelRelease();
                else if (installed.TryStartRelease())
                    return FootRelease.Started;
            }

            return installed.IsReleasing ? FootRelease.Pending : FootRelease.None;
        }

        return (StartChannel(0), StartChannel(1));
    }

    private void ApplyFootChannelReleases(
        Guid agentId,
        Agent agent,
        RemoteAgentActionState state,
        (FootRelease Channel0, FootRelease Channel1) releases)
    {
        if (releases.Channel0 == FootRelease.Started) TryReleaseFootChannel(agent, 0, ref state.Channel0Override);
        if (releases.Channel1 == FootRelease.Started) TryReleaseFootChannel(agent, 1, ref state.Channel1Override);
        if (state.HasPendingFootRelease)
            _pendingFootReleaseAgentIds.Add(agentId);
    }

    private void RetryFootChannelReleases()
    {
        if (_pendingFootReleaseAgentIds.Count == 0) return;

        List<Guid> completed = null;
        using var allowed = new AllowedThread();
        foreach (Guid agentId in _pendingFootReleaseAgentIds)
        {
            RemoteAgentActionState state = _agentStates[agentId];
            RemoteActionSequence latest = state.LastSequence.Value;
            if (!TryGetCurrentRemoteTarget(agentId, latest.ControllerId, latest.BattleHostEpoch,
                latest.AuthorityRevision, out var info))
            {
                state.Channel0Override.CancelRelease();
                state.Channel1Override.CancelRelease();
                (completed ??= new List<Guid>()).Add(agentId);
                continue;
            }

            TryReleaseFootChannel(info.Agent, 0, ref state.Channel0Override);
            TryReleaseFootChannel(info.Agent, 1, ref state.Channel1Override);
            if (state.HasPendingFootRelease) continue;

            (completed ??= new List<Guid>()).Add(agentId);
        }

        if (completed != null) _pendingFootReleaseAgentIds.ExceptWith(completed);
    }

    private void TryReleaseFootChannel(Agent agent, int channel, ref ActionOverride installed)
    {
        if (!installed.IsReleasing) return;

        // Drop the release once the channel no longer plays the installed clip, including a guard
        // reaction restarted on the same index.
        if (!CanReleaseAction(agent, channel, installed))
        {
            installed = default;
            return;
        }

        bool cleared = ReleaseActionChannel(agent, channel, installed);
        bool exhausted = installed.RecordResult(cleared);
        if (exhausted)
            Logger.Warning("Failed to release action {Action} on channel {Channel} for agent {AgentIndex}",
                installed.Index, channel, agent.Index);
    }

    private bool ReleaseActionChannel(Agent agent, int channel, ActionOverride installed)
    {
        var (releaseFlags, blendInPeriod, forceFaceMorphRestart) = installed.IsGuardPresentation
            ? (AnimFlags.anf_restart, RetainedGuardReleaseBlendPeriod, false)
            : ((AnimFlags)0, NativeActionBlendPeriod, true);
#if DEBUG
        string traceName = installed.IsGuardPresentation ? "retained-guard-release" : "foot-locomotion-release";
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
                releaseFlags,
                traceName);
        }
#endif
        return agent.SetActionChannel(
            channel,
            ActionIndexCache.act_none,
            ignorePriority: true,
            additionalFlags: releaseFlags,
            blendInPeriod: blendInPeriod,
            forceFaceMorphRestart: forceFaceMorphRestart);
    }
}
