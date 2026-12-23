using ProtoBuf;
using Missions.Agents.Handlers;
using Missions.Agents;
#if DEBUG
using Missions.Diagnostics;
#endif
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Packets
{
    [ProtoContract(SkipConstructor = true)]
    public class AgentActionData
    {
        internal const Agent.MovementControlFlag DefendMovementFlagsMask =
            Agent.MovementControlFlag.DefendMask | Agent.MovementControlFlag.DefendBlock;
        private const Agent.EventControlFlag StanceEvents =
            Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Stand;

        /// <summary>Which action channels are left to native foot locomotion.</summary>
        [Flags]
        internal enum FootLocomotionChannels : byte
        {
            None = 0,
            Channel0 = 1,
            Channel1 = 2,
            Captured = 4,
        }

        internal static bool CaptureCrouchMode(Agent agent) =>
            agent.IsHuman && agent.CrouchMode && CanChangeStance(agent);

        internal static bool HasScriptedCrouch(Agent agent) =>
            (agent.GetScriptedFlags() & Agent.AIScriptedFrameFlags.Crouch) != 0;

        private static bool CanChangeStance(Agent agent) => !agent.HasMount && !agent.IsInWater();

        /// <summary>The action index and type captured for one channel.</summary>
        internal readonly struct ActionChannel
        {
            public readonly int Index;
            public readonly Agent.ActionCodeType Type;

            public ActionChannel(int index, Agent.ActionCodeType type)
            {
                Index = index;
                Type = type;
            }
        }

        /// <summary>The action index and type for each channel in one agent observation.</summary>
        internal readonly struct ActionChannels
        {
            public readonly ActionChannel Channel0;
            public readonly ActionChannel Channel1;

            public ActionChannels(Agent agent)
            {
                Channel0 = new ActionChannel(agent.GetCurrentAction(0).Index, agent.GetCurrentActionType(0));
                Channel1 = new ActionChannel(agent.GetCurrentAction(1).Index, agent.GetCurrentActionType(1));
            }

            public ActionChannel ForChannel(int channel) => channel switch
            {
                0 => Channel0,
                1 => Channel1,
                // The missing channel (-1) uses Other so both guard flags stay false.
                _ => new ActionChannel(ActionIndexCache.act_none.Index, Agent.ActionCodeType.Other)
            };
        }

        // MBAPI.IMBAnimation is a non-public static field. The publicizer makes it compile, but the
        // emitted IgnoresAccessChecksTo isn't honored in every runtime load context (it throws
        // FieldAccessException in live play). Reflecting a non-public static field always works, so
        // resolve action names through here instead of touching MBAPI.IMBAnimation directly.
        private static readonly FieldInfo AnimationField =
            typeof(MBAPI).GetField("IMBAnimation", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static MethodInfo getActionNameWithCode;

        // Static because every caller, including the Harmony-patched lookup, is static, and action codes are fixed per process.
        private static readonly ActionNameCache NameCache = new ActionNameCache(
            ReadNativeActionName,
            actionName => ActionIndexCache.Create(actionName).Index);

        // Kept un-inlined so a Harmony patch on it still wins in callers that were JITted first.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string GetActionNameWithCode(int actionCode) =>
            NameCache.GetName(actionCode);

        internal static bool IsRangedSiegeUsageAction(int actionCode) =>
            actionCode >= 0
            && NameCache.Describe(actionCode, GetActionNameWithCode(actionCode))?.IsRangedSiegeUsage == true;

        internal static bool IsOrderGestureAction(int actionCode) =>
            actionCode >= 0
            && NameCache.Describe(actionCode, GetActionNameWithCode(actionCode))?.IsOrderGesture == true;

        internal static bool IsVoiceOwnedOrderGesture(Agent agent, ActionChannels channels) =>
            agent == Mission.Current?.MainAgent && IsVoiceReplayedOrderGestureAction(channels.Channel1.Index);

        private static bool IsVoiceReplayedOrderGestureAction(int actionCode) =>
            actionCode >= 0 && OrderGestureBlock.OwnsGesture(GetActionNameWithCode(actionCode));

        internal static bool IsFootLocomotionAction(int actionCode) =>
            actionCode >= 0
            && NameCache.Describe(actionCode, GetActionNameWithCode(actionCode))?.IsFootLocomotion == true;

        private static string ReadNativeActionName(int actionCode)
        {
            var animation = AnimationField?.GetValue(null);
            if (animation == null) return null;

            if (getActionNameWithCode == null)
            {
                getActionNameWithCode = animation.GetType().GetMethod("GetActionNameWithCode", new[] { typeof(int) });
            }

            return getActionNameWithCode?.Invoke(animation, new object[] { actionCode }) as string;
        }

        internal static bool TryResolveActionIndex(
            int actionIndex,
            out ActionIndexCache action)
        {
            string actionName = GetActionNameWithCode(actionIndex);
            if (actionName != null)
            {
                action = new ActionIndexCache(NameCache.ResolveIndex(actionIndex, actionName));
                return action.Index >= 0;
            }

            // The E2E runtime has no animation resolver. Keep its narrow raw-index fallback without
            // allowing an unknown wire index through when the live engine can validate it.
            if (actionIndex >= 0 && AnimationField?.GetValue(null) == null)
            {
                action = new ActionIndexCache(actionIndex);
                return true;
            }

            action = ActionIndexCache.act_none;
            return false;
        }

        internal static Agent.MovementControlFlag GetDefendMovementFlags(
            Agent.MovementControlFlag movementFlags)
        {
            return movementFlags & DefendMovementFlagsMask;
        }

        internal static Agent.MovementControlFlag GetEffectiveDefendMovementFlags(
            Agent agent,
            ActionChannels actionChannels)
        {
            Agent.MovementControlFlag defendFlags =
                GetDefendMovementFlags(agent.MovementFlags);
            if (defendFlags != Agent.MovementControlFlag.None)
                return defendFlags;

            if (agent.HasMount)
            {
                defendFlags = GetDefendMovementFlags(
                    agent.GetDefendMovementFlag());
                // Mounted aim reports a defend direction even while idle. DefendBlock is the held-input bit.
                if ((defendFlags & Agent.MovementControlFlag.DefendBlock) != 0)
                    return defendFlags;
            }

            if (!IsDefendingAction(actionChannels.Channel0.Type) && !IsDefendingAction(actionChannels.Channel1.Type))
                return Agent.MovementControlFlag.None;

            // Guard actions can outlive the frame's defend flags, so recompute them while the action is active.
            defendFlags = GetDefendMovementFlags(agent.GetDefendMovementFlag());
            if (defendFlags != Agent.MovementControlFlag.None)
                return defendFlags;

            // Mounted directionless guards still need held defend input on the puppet. On foot, a lingering
            // release animation must not synthesize a fresh block after native input has cleared.
            return agent.HasMount
                ? Agent.MovementControlFlag.DefendBlock
                : Agent.MovementControlFlag.None;
        }

        internal static void ApplyDefendMovementFlags(
            Agent agent,
            Agent.MovementControlFlag defendFlags)
        {
            Agent.MovementControlFlag movementFlags =
                agent.MovementFlags & ~DefendMovementFlagsMask;
            agent.MovementFlags = movementFlags | GetDefendMovementFlags(defendFlags);
        }

        internal static void ApplyGuardState(
            Agent agent,
            Agent.GuardMode guardMode,
            bool force = false)
        {
            if (IsGuardMode(guardMode))
            {
                if (force || agent.CurrentGuardMode != guardMode)
                    agent.SetWeaponGuard(GuardModeToUsageDirection(guardMode));
                return;
            }

            if (guardMode == Agent.GuardMode.None &&
                (force || IsGuardMode(agent.CurrentGuardMode)))
            {
                agent.ResetGuard();
            }
        }

        internal static void ApplyGuardDirectionTransition(
            Agent agent,
            Agent.GuardMode guardMode)
        {
            if (!IsGuardMode(guardMode))
                return;

            agent.ResetGuard();
            ApplyGuardState(agent, guardMode, force: true);
        }

        private static void ClearMountedGuardDirectionAction(
            Agent agent,
            int channel)
        {
            // Retire the cyclic sibling before native guard input can select it again.
#if DEBUG
            MissionActionDiagnostics.RecordActionCommand(
                agent,
                channel,
                ActionIndexCache.act_none.Index,
                startProgress: 0f,
                AnimFlags.anf_restart,
                "mounted-guard-clear");
#endif
            agent.SetActionChannel(
                channel,
                ActionIndexCache.act_none,
                ignorePriority: true,
                additionalFlags: AnimFlags.anf_restart,
                forceFaceMorphRestart: false);
        }

        internal static bool IsGuardMode(Agent.GuardMode guardMode) =>
            guardMode == Agent.GuardMode.Up
            || guardMode == Agent.GuardMode.Down
            || guardMode == Agent.GuardMode.Left
            || guardMode == Agent.GuardMode.Right;

        internal static bool IsGuardInputHeld(Agent.MovementControlFlag defendFlags, Agent.GuardMode guardMode) =>
            defendFlags != Agent.MovementControlFlag.None || IsGuardMode(guardMode);

        internal static Agent.GuardMode GetGuardModeFromDefendFlags(
            Agent.MovementControlFlag defendFlags)
        {
            if ((defendFlags & Agent.MovementControlFlag.DefendDown) != 0)
                return Agent.GuardMode.Down;
            if ((defendFlags & Agent.MovementControlFlag.DefendUp) != 0)
                return Agent.GuardMode.Up;
            if ((defendFlags & Agent.MovementControlFlag.DefendLeft) != 0)
                return Agent.GuardMode.Left;
            if ((defendFlags & Agent.MovementControlFlag.DefendRight) != 0)
                return Agent.GuardMode.Right;

            return Agent.GuardMode.None;
        }

        internal static Agent.GuardMode GetEffectiveGuardMode(
            Agent agent,
            Agent.MovementControlFlag defendFlags,
            Agent.GuardMode actionGuardMode)
        {
            Agent.GuardMode guardMode = agent.CurrentGuardMode;
            if (!agent.HasMount && IsGuardMode(guardMode))
                return guardMode;

            if (defendFlags == Agent.MovementControlFlag.None)
            {
                return IsGuardMode(guardMode)
                    ? guardMode
                    : Agent.GuardMode.None;
            }

            if (agent.HasMount && IsGuardMode(actionGuardMode))
                return actionGuardMode;

            guardMode = agent.CurrentGuardMode;
            if (IsGuardMode(guardMode))
                return guardMode;

            Agent.GuardMode flagGuardMode =
                GetGuardModeFromDefendFlags(defendFlags);
            if (IsGuardMode(flagGuardMode))
                return flagGuardMode;

            guardMode = GetGuardModeFromDefendDirection(
                agent.GetCurrentActionDirection(1));
            if (IsGuardMode(guardMode))
                return guardMode;

            return GetGuardModeFromDefendDirection(
                agent.GetCurrentActionDirection(0));
        }

        internal static Agent.MovementControlFlag AlignDefendDirection(
            Agent.MovementControlFlag defendFlags,
            Agent.GuardMode guardMode)
        {
            if (defendFlags == Agent.MovementControlFlag.None ||
                !IsGuardMode(guardMode))
            {
                return defendFlags;
            }

            return (defendFlags &
                    ~Agent.MovementControlFlag.DefendDirMask) |
                GuardModeToDefendFlag(guardMode);
        }

        internal static bool IsDefendingAction(Agent.ActionCodeType actionType)
        {
            return (actionType >= Agent.ActionCodeType.DefendAllBegin
                    && actionType < Agent.ActionCodeType.DefendAllEnd)
                || actionType == Agent.ActionCodeType.Guard;
        }

        internal static bool IsGuardPresentationAction(
            Agent.ActionCodeType actionType)
        {
            return IsDefendingAction(actionType)
                || IsGuardReactionAction(actionType);
        }

        internal static bool IsGuardReactionAction(
            Agent.ActionCodeType actionType)
        {
            return actionType == Agent.ActionCodeType.ParriedMelee
                || actionType == Agent.ActionCodeType.BlockedMelee;
        }

        internal static bool IsDefendingParry(Agent agent, int channel, Agent.ActionCodeType actionType) =>
            IsDefendingAction(actionType) && agent.GetCurrentActionStage(channel) == Agent.ActionStage.DefendParry;

        internal static bool IsGuardReaction(Agent agent, int channel)
        {
            ActionIndexCache action = agent.GetCurrentAction(channel);
            if (action == ActionIndexCache.act_none)
                return false;

            Agent.ActionCodeType actionType = agent.GetCurrentActionType(channel);
            return IsGuardReactionAction(actionType)
                || IsDefendingParry(agent, channel, actionType);
        }

        internal static (int Action, int Presentation) SelectGuardChannels(
            ActionChannels channels, bool isMounted, int selectedChannel = -1)
        {
            // The selected channel is an explicit reaction or the guard channel left to native input.
            if (selectedChannel >= 0) return (selectedChannel, isMounted ? selectedChannel : -1);
            if (!isMounted)
                return (GetDefendingActionChannel(channels), -1);

            if (IsGuardReactionAction(channels.Channel1.Type)) return (1, 1);
            if (IsGuardReactionAction(channels.Channel0.Type)) return (0, 0);

            int defendingChannel = GetDefendingActionChannel(channels);
            return (defendingChannel, defendingChannel);
        }

        private static int GetDefendingActionChannel(ActionChannels actionChannels)
        {
            if (IsDefendingAction(actionChannels.Channel1.Type))
                return 1;
            if (IsDefendingAction(actionChannels.Channel0.Type))
                return 0;

            return -1;
        }

        private static Agent.GuardMode GetGuardModeFromDefendDirection(
            Agent.UsageDirection direction) =>
            direction switch
            {
                Agent.UsageDirection.DefendUp => Agent.GuardMode.Up,
                Agent.UsageDirection.DefendDown => Agent.GuardMode.Down,
                Agent.UsageDirection.DefendLeft => Agent.GuardMode.Left,
                Agent.UsageDirection.DefendRight => Agent.GuardMode.Right,
                _ => Agent.GuardMode.None
            };

        internal static (Agent.GuardMode Mode, int Channel) ObserveDefendingAction(
            Agent agent, ActionChannels channels)
        {
            Agent.GuardMode guardMode = GetGuardModeForDefendingChannel(agent, 1, channels.Channel1.Type);
            if (IsGuardMode(guardMode))
                return (guardMode, 1);

            guardMode = GetGuardModeForDefendingChannel(agent, 0, channels.Channel0.Type);
            return (guardMode, IsGuardMode(guardMode) ? 0 : -1);
        }

        internal static bool IsSettledGuard(
            Agent agent,
            (Agent.GuardMode Mode, int Channel) observedGuard,
            Agent.GuardMode expectedGuard)
        {
            return observedGuard.Channel >= 0 && observedGuard.Mode == expectedGuard
                && agent.GetCurrentActionStage(observedGuard.Channel) == Agent.ActionStage.Defend;
        }

        internal static Agent.GuardMode GetGuardModeForDefendingChannel(
            Agent agent,
            int channel,
            Agent.ActionCodeType actionType)
        {
            if (!IsDefendingAction(actionType))
                return Agent.GuardMode.None;

            return GetGuardModeFromDefendDirection(
                agent.GetCurrentActionDirection(channel));
        }

        private static Agent.MovementControlFlag GuardModeToDefendFlag(
            Agent.GuardMode guardMode) =>
            guardMode switch
            {
                Agent.GuardMode.Up =>
                    Agent.MovementControlFlag.DefendUp,
                Agent.GuardMode.Down =>
                    Agent.MovementControlFlag.DefendDown,
                Agent.GuardMode.Left =>
                    Agent.MovementControlFlag.DefendLeft,
                Agent.GuardMode.Right =>
                    Agent.MovementControlFlag.DefendRight,
                _ => Agent.MovementControlFlag.None
            };

        private static Agent.UsageDirection GuardModeToUsageDirection(
            Agent.GuardMode guardMode) =>
            guardMode switch
            {
                Agent.GuardMode.Up => Agent.UsageDirection.AttackUp,
                Agent.GuardMode.Down => Agent.UsageDirection.AttackDown,
                Agent.GuardMode.Left => Agent.UsageDirection.AttackLeft,
                Agent.GuardMode.Right => Agent.UsageDirection.AttackRight,
                _ => Agent.UsageDirection.None
            };

        private static int ToWireGuardState(Agent.GuardMode guardMode) =>
            IsGuardMode(guardMode) ? (int)guardMode + 1 : 0;

        private static Agent.GuardMode FromWireGuardState(int guardState) =>
            guardState > 0 ? (Agent.GuardMode)(guardState - 1) : Agent.GuardMode.None;

        public AgentActionData(Agent agent)
            : this(agent, new ActionChannels(agent))
        {
        }

        private AgentActionData(Agent agent, ActionChannels actionChannels)
            : this(agent, actionChannels, GetEffectiveDefendMovementFlags(agent, actionChannels))
        {
        }

        private AgentActionData(
            Agent agent,
            ActionChannels actionChannels,
            Agent.MovementControlFlag defendFlags)
            : this(
                agent,
                actionChannels,
                defendFlags,
                GetEffectiveGuardMode(
                    agent,
                    defendFlags,
                    ObserveDefendingAction(agent, actionChannels).Mode))
        {
        }

        internal AgentActionData(
            Agent agent,
            ActionChannels actionChannels,
            Agent.MovementControlFlag defendFlags,
            Agent.GuardMode guardMode,
            int guardReactionChannel = -1,
            FootLocomotionChannels footLocomotion = FootLocomotionChannels.None)
            : this(
                agent,
                actionChannels,
                defendFlags,
                guardMode,
                guardReactionChannel,
                GetCurrentActionSpeed(agent, 0),
                GetCurrentActionSpeed(agent, 1),
                AgentEquipmentData.TryCapture(agent, out var equipment) ? equipment : (AgentEquipmentData?)null,
                footLocomotion: footLocomotion)
        {
        }

        // The equipment is passed in by the caller that already captured it this frame, so it isn't read twice.
        internal AgentActionData(
            Agent agent,
            ActionChannels actionChannels,
            Agent.MovementControlFlag defendFlags,
            Agent.GuardMode guardMode,
            int guardReactionChannel,
            float? action0Speed,
            float? action1Speed,
            AgentEquipmentData? capturedEquipment,
            int omittedGuardChannel = -1,
            FootLocomotionChannels footLocomotion = FootLocomotionChannels.None,
            bool? crouchMode = null)
        {
            Equipment = capturedEquipment;
            bool isPlayerControlled =
                agent.Controller == AgentControllerType.Player;

            if (IsGuardMode(guardMode))
            {
                defendFlags = AlignDefendDirection(
                    defendFlags,
                    guardMode);
                if (isPlayerControlled)
                {
                    defendFlags |=
                        Agent.MovementControlFlag.DefendBlock;
                }
            }

            FootState = (byte)footLocomotion;
            MovementFlag = (uint)GetDefendMovementFlags(defendFlags);
            EventFlag = (uint)(agent.EventControlFlags & ~StanceEvents);
            CrouchMode = crouchMode ?? CaptureCrouchMode(agent);
            GuardState = ToWireGuardState(guardMode);

            bool hasGuardReaction = guardReactionChannel >= 0 && guardReactionChannel <= 1;
            UsesNativeGuardPose = !hasGuardReaction && omittedGuardChannel >= 0;
            OrderGestureOmitted = IsVoiceOwnedOrderGesture(agent, actionChannels);
            var (guardActionChannel, guardPresentationChannel) = SelectGuardChannels(
                actionChannels, agent.HasMount, hasGuardReaction ? guardReactionChannel : omittedGuardChannel);
            GuardPresentationChannelWire = guardPresentationChannel + 1;
            GuardActionChannelWire = guardActionChannel + 1;
            Agent.ActionCodeType guardActionType = actionChannels.ForChannel(guardActionChannel).Type;
            GuardActionIsDefending = IsDefendingAction(guardActionType);
            GuardActionIsReaction = hasGuardReaction || IsGuardReactionAction(guardActionType);
            IsMounted = agent.HasMount;
            IsPlayerControlled = isPlayerControlled;

            if (HasActionSnapshot(0))
            {
                Action0IndexWire = actionChannels.Channel0.Index;
                Action0Progress = agent.GetCurrentActionProgress(0);
                Action0Flag = (ulong)agent.GetCurrentAnimationFlag(0);
                Action0Speed = action0Speed;
            }
            if (HasActionSnapshot(1))
            {
                Action1IndexWire = actionChannels.Channel1.Index + 1;
                Action1Progress = agent.GetCurrentActionProgress(1);
                Action1Flag = (ulong)agent.GetCurrentAnimationFlag(1);
                Action1Speed = action1Speed;
            }
        }

        // Each channel reports the accepted action, including act_none for a clear. Null means no transition.
        public (ActionIndexCache? Channel0, ActionIndexCache? Channel1) Apply(
            Agent agent,
            IAgentVisualActionAccessor visualActionAccessor,
            bool suppressMountedGuardActionTransition = false,
            bool neutralizeMountedGuardDirection = false)
        {
            Agent.MovementControlFlag movementFlags = (Agent.MovementControlFlag)MovementFlag;
            // Older senders can still include stance events in the serialized flags.
            agent.EventControlFlags |= (Agent.EventControlFlag)EventFlag & ~StanceEvents;
            if (neutralizeMountedGuardDirection)
            {
                movementFlags &=
                    ~Agent.MovementControlFlag.DefendDirMask;
            }
            // Apply held input before action transitions so an explicit guard direction remains the final native command.
            ApplyDefendMovementFlags(agent, movementFlags);
            return ApplyActionChannels(agent, visualActionAccessor, suppressMountedGuardActionTransition);
        }

        // False leaves the stance queued until the puppet can accept it.
        internal static bool TryApplyStance(Agent agent, bool crouching)
        {
            if (!agent.IsHuman) return true;

            Agent.EventControlFlag currentEvents = agent.EventControlFlags;
            bool stanceDiffers = agent.CrouchMode != crouching;
            bool scriptedCrouch = HasScriptedCrouch(agent);
            bool alreadyStanding = !crouching && !stanceDiffers && !scriptedCrouch
                && (currentEvents & StanceEvents) == Agent.EventControlFlag.None;
            if (alreadyStanding) return true;

            bool canChangeStance = CanChangeStance(agent);
            // Match the native controller's persistent stance as well as its one-frame event.
            bool desiredCrouch = canChangeStance && crouching;
            if (scriptedCrouch != desiredCrouch)
            {
                // Native crouch needs an unlocked movement frame.
                if (desiredCrouch && agent.CurrentlyUsedGameObject == null)
                    agent.ClearTargetFrame();
                agent.SetCrouchMode(desiredCrouch);
            }

            // Use the latest stance if several snapshots apply before the native tick.
            Agent.EventControlFlag events = currentEvents & ~StanceEvents;
            if (canChangeStance && stanceDiffers)
                events |= crouching ? Agent.EventControlFlag.Crouch : Agent.EventControlFlag.Stand;
            if (events != currentEvents)
                agent.EventControlFlags = events;

            bool stanceSettled = canChangeStance || (!crouching && !stanceDiffers);
            return stanceSettled;
        }

        internal (ActionIndexCache? Channel0, ActionIndexCache? Channel1) ApplyActionChannels(
            Agent agent,
            IAgentVisualActionAccessor visualActionAccessor,
            bool suppressMountedGuardActionTransition = false)
        {
            // Install action transitions, but let an unchanged native action advance on its local timeline.
            var appliedAction0 = ApplyActionChannel(
                agent,
                visualActionAccessor,
                channel: 0,
                Action0Index,
                Action0Progress,
                Action0Flag,
                Action0Speed,
                suppressMountedGuardActionTransition);
            var appliedAction1 = ApplyActionChannel(
                agent,
                visualActionAccessor,
                channel: 1,
                Action1Index,
                Action1Progress,
                Action1Flag,
                Action1Speed,
                suppressMountedGuardActionTransition);
            return (appliedAction0, appliedAction1);
        }

        private ActionIndexCache? ApplyActionChannel(
            Agent agent,
            IAgentVisualActionAccessor visualActionAccessor,
            int channel,
            int actionIndex,
            float actionProgress,
            ulong actionFlag,
            float? actionSpeed,
            bool suppressMountedGuardActionTransition)
        {
            bool suppressTransition =
                !HasActionSnapshot(channel)
                || ShouldReleaseFootChannel(channel)
                || ShouldSuppressReleasedPlayerGuardAction(channel)
                || (suppressMountedGuardActionTransition
                    && GuardActionChannel == channel)
                || ShouldPreserveCurrentGuardReaction(agent, channel);
            if (suppressTransition) return null;

            float resolvedActionSpeed = actionSpeed ?? 1f;
            if (!NeedsActionTransition(
                    agent,
                    channel,
                    actionIndex,
                    visualActionAccessor,
                    preserveVisibleAction:
                        IsMounted && GuardActionChannel == channel,
                    preserveCurrentGuardReaction: false))
            {
                if (actionSpeed.HasValue
                    && actionIndex >= 0
                    && agent.GetCurrentAction(channel).Index == actionIndex)
                {
                    agent.SetCurrentActionSpeed(channel, resolvedActionSpeed);
                }
                return null;
            }

            if (!TryResolveActionTransition(
                    agent,
                    channel,
                    actionIndex,
                    out ActionIndexCache action))
            {
                return null;
            }

            bool forceGuardDirectionTransition =
                ShouldForceMountedGuardDirectionTransition(
                    agent,
                    channel);
            AnimFlags actionFlags = (AnimFlags)actionFlag;
            if (forceGuardDirectionTransition)
            {
                ClearMountedGuardDirectionAction(agent, channel);
                ApplyGuardDirectionTransition(agent, GuardMode);
                actionFlags |= AnimFlags.anf_restart;
            }
#if DEBUG
            MissionActionDiagnostics.RecordActionCommand(
                agent,
                channel,
                action.Index,
                actionProgress,
                actionFlags,
                "action-packet");
#endif
            bool applied = agent.SetActionChannel(
                channel,
                action,
                ignorePriority: forceGuardDirectionTransition || action == ActionIndexCache.act_none,
                additionalFlags: actionFlags,
                actionSpeed: resolvedActionSpeed,
                startProgress: actionProgress);
            return applied ? action : null;
        }

        // Agent exposes only a speed setter, so read the rendered channel through its publicized skeleton API.
        internal static float GetCurrentActionSpeed(Agent agent, int channel)
        {
            Skeleton skeleton = null;
            try
            {
                MBAgentVisuals visuals = agent?.AgentVisuals;
                if (ReferenceEquals(visuals, null) || !visuals.IsValid()) return 1f;

                skeleton = visuals.GetSkeleton();
                if (ReferenceEquals(skeleton, null)) return 1f;

                float speed = skeleton.GetAnimationSpeedAtChannel(channel);
                return float.IsNaN(speed) || float.IsInfinity(speed)
                    ? 1f
                    : Math.Max(0f, speed);
            }
            catch (NullReferenceException)
            {
                return 1f;
            }
            finally
            {
                if (!ReferenceEquals(skeleton, null))
                    skeleton.ManualInvalidate();
            }
        }

        private bool ShouldSuppressReleasedPlayerGuardAction(
            int channel)
        {
            return IsPlayerControlled
                && GuardActionChannel == channel
                && GuardActionIsDefending
                && !HasHeldGuardInput;
        }

        private bool TryResolveActionTransition(
            Agent agent,
            int channel,
            int actionIndex,
            out ActionIndexCache action)
        {
            // A released action has no animation name, but must clear the replicated use pose.
            if (actionIndex == ActionIndexCache.act_none.Index)
            {
                action = ActionIndexCache.act_none;
                // Keep a replayed order gesture on channel 1 when a sheathe snapshot in the same drain would release it.
                if (channel == 1 && IsPlayerControlled && Equipment?.MainHandIndex == (int)EquipmentIndex.None
                    && IsVoiceReplayedOrderGestureAction(agent.GetCurrentAction(1).Index))
                    return false;

                // Retained guard cleanup releases its own action; other guard presentations decay locally.
                return !IsGuardPresentationAction(agent.GetCurrentActionType(channel));
            }

            string actionName = GetActionNameWithCode(actionIndex);
            if (actionName != null)
            {
                action = new ActionIndexCache(NameCache.ResolveIndex(actionIndex, actionName));
                return true;
            }

            Agent.GuardMode currentActionGuardMode =
                GetGuardModeFromDefendDirection(
                    agent.GetCurrentActionDirection(channel));
            if (actionIndex >= 0
                && IsMounted
                && GuardActionChannel == channel
                && IsGuardMode(GuardMode)
                && IsGuardMode(currentActionGuardMode)
                && currentActionGuardMode != GuardMode)
            {
                // The synchronized native index is sufficient when a stale sibling guard must transition.
                action = new ActionIndexCache(actionIndex);
                return true;
            }

            action = new ActionIndexCache(-1);
            return false;
        }

        private bool ShouldForceMountedGuardDirectionTransition(
            Agent agent,
            int channel)
        {
            if (!IsMounted
                || GuardActionChannel != channel
                || !IsGuardMode(GuardMode))
            {
                return false;
            }

            Agent.GuardMode currentActionGuardMode =
                GetGuardModeFromDefendDirection(
                    agent.GetCurrentActionDirection(channel));
            // Equal-priority mounted guard siblings can reject this one-shot transition.
            return IsGuardMode(currentActionGuardMode)
                && currentActionGuardMode != GuardMode;
        }

        private static bool NeedsActionTransition(
            Agent agent,
            int channel,
            int expectedActionIndex,
            IAgentVisualActionAccessor visualActionAccessor,
            bool preserveVisibleAction,
            bool preserveCurrentGuardReaction)
        {
            if (preserveCurrentGuardReaction)
                return false;

            ActionIndexCache currentAction =
                agent.GetCurrentAction(channel);
            if (currentAction != ActionIndexCache.act_none)
                return currentAction.Index != expectedActionIndex;
            if (expectedActionIndex == ActionIndexCache.act_none.Index)
                return false;
            if (!preserveVisibleAction)
                return true;

            ActionIndexCache expectedAction =
                new ActionIndexCache(expectedActionIndex);
            return !visualActionAccessor.IsActionVisible(
                agent,
                channel,
                in expectedAction);
        }

        internal bool ShouldPreserveCurrentGuardReaction(
            Agent agent,
            int channel)
        {
            if (GuardActionIsReaction
                || GuardActionChannel != channel
                || !GuardActionIsDefending
                || !HasHeldGuardInput)
            {
                return false;
            }

            Agent.ActionCodeType actionType =
                agent.GetCurrentActionType(channel);
            if (IsGuardReactionAction(actionType))
                return true;

            Agent.GuardMode currentActionGuardMode =
                GetGuardModeFromDefendDirection(
                    agent.GetCurrentActionDirection(channel));
            if (IsGuardMode(GuardMode)
                && IsGuardMode(currentActionGuardMode)
                && currentActionGuardMode != GuardMode)
            {
                return false;
            }

            return IsDefendingParry(agent, channel, actionType);
        }

        internal const int Action0ProgressField = 1;
        internal const int Action0FlagField = 2;
        internal const int Action0IndexField = 3;
        internal const int Action1ProgressField = 4;
        internal const int Action1FlagField = 5;
        internal const int Action1IndexField = 6;
        internal const int Action0SpeedField = 13;
        internal const int Action1SpeedField = 14;

        [ProtoMember(Action0ProgressField)]
        public float Action0Progress { get; }
        [ProtoMember(Action0FlagField)]
        public ulong Action0Flag { get; }
        [ProtoMember(Action0IndexField)]
        private int Action0IndexWire { get; set; }
        // Channel 0 keeps its unshifted wire index. Zero is a valid action index when a snapshot is present.
        private int Action0Index => HasActionSnapshot(0) ? Action0IndexWire : ActionIndexCache.act_none.Index;
        [ProtoMember(Action1ProgressField)]
        public float Action1Progress { get; }
        [ProtoMember(Action1FlagField)]
        public ulong Action1Flag { get; }
        // Shifted by one so protobuf omits act_none (-1) instead of writing a 10-byte varint.
        [ProtoMember(Action1IndexField)]
        private int Action1IndexWire { get; set; }
        private int Action1Index => Action1IndexWire - 1;
        [ProtoMember(7)]
        public uint MovementFlag { get; }
        [ProtoMember(8)]
        public uint EventFlag { get; }
        [ProtoMember(9)]
        public byte StateFlags { get; private set; }
        [ProtoMember(10)]
        public int GuardState { get; }
        // Shifted by one so protobuf omits the usual no-channel (-1) value.
        [ProtoMember(11)]
        private int GuardPresentationChannelWire { get; set; }
        public int GuardPresentationChannel => GuardPresentationChannelWire - 1;
        [ProtoMember(12)]
        private int GuardActionChannelWire { get; set; }
        public int GuardActionChannel => GuardActionChannelWire - 1;
        // Nullable keeps packets from older peers (where these fields are absent) at the native 1x default.
        [ProtoMember(Action0SpeedField)]
        public float? Action0Speed { get; }
        [ProtoMember(Action1SpeedField)]
        public float? Action1Speed { get; }
        [ProtoMember(15)]
        public AgentEquipmentData? Equipment { get; private set; }
        [ProtoMember(16)]
        public long EquipmentRevision { get; private set; }

        [ProtoMember(17)]
        public long AuthorityRevision { get; private set; }

        [ProtoMember(18)]
        public AgentPilotSeatData? PilotSeat { get; private set; }

        // Bits 1 and 2 identify channels left to movement, bit 4 marks captured foot state. Three bits do not fit
        // in the remaining StateFlags bit, and older senders leave this field at zero.
        [ProtoMember(19)]
        private byte FootState { get; set; }

        internal AgentActionData WithPilotSeat(AgentPilotSeatData? pilotSeat)
        {
            var snapshot = (AgentActionData)MemberwiseClone();
            snapshot.PilotSeat = pilotSeat;
            return snapshot;
        }

        internal AgentActionData WithEquipment(long revision, AgentEquipmentData? equipment,
            long? authorityRevision = null)
        {
            var snapshot = (AgentActionData)MemberwiseClone();
            snapshot.EquipmentRevision = revision;
            if (authorityRevision.HasValue) snapshot.AuthorityRevision = authorityRevision.Value;
            snapshot.Equipment = equipment;
            return snapshot;
        }

        private static bool UsesFootLocomotion(FootLocomotionChannels state, int channel) => channel switch
        {
            0 => (state & FootLocomotionChannels.Channel0) != 0,
            1 => (state & FootLocomotionChannels.Channel1) != 0,
            _ => false,
        };

        internal bool UsesFootLocomotion(int channel) => UsesFootLocomotion((FootLocomotionChannels)FootState, channel);

        internal bool HasFootState => (FootState & (byte)FootLocomotionChannels.Captured) != 0;

        // An omitted guard has no snapshot. Only an explicit act_none or a movement channel releases a clip.
        internal bool ShouldReleaseFootChannel(int channel) =>
            ReleasesFootChannel((FootLocomotionChannels)FootState, channel, GetActionSnapshot(channel)?.Index);

        internal bool PublishesActionOn(int channel) => GetActionSnapshot(channel) is { Index: >= 0 };

        internal static bool ReleasesFootChannel(FootLocomotionChannels state, int channel, int? actionIndex) =>
            UsesFootLocomotion(state, channel)
            || ((state & FootLocomotionChannels.Captured) != 0 && actionIndex == ActionIndexCache.act_none.Index);

        [ProtoIgnore]
        public bool CrouchMode
        {
            get => HasFlag(1);
            private set => SetFlag(1, value);
        }
        [ProtoIgnore]
        public bool IsMounted
        {
            get => HasFlag(2);
            private set => SetFlag(2, value);
        }
        [ProtoIgnore]
        public bool GuardActionIsDefending
        {
            get => HasFlag(4);
            private set => SetFlag(4, value);
        }
        [ProtoIgnore]
        public bool IsPlayerControlled
        {
            get => HasFlag(8);
            private set => SetFlag(8, value);
        }
        [ProtoIgnore]
        public bool GuardActionIsReaction
        {
            get => HasFlag(16);
            private set => SetFlag(16, value);
        }

        // The omitted guard channel follows native input. Keep the recovery pose after a reaction and the
        // first matching mounted pose after a direction change explicit so the receiver can resume replay.
        [ProtoIgnore]
        internal bool UsesNativeGuardPose
        {
            get => HasFlag(32);
            private set => SetFlag(32, value);
        }

        // The voice replay owns channel 1 while its order gesture is active.
        [ProtoIgnore]
        internal bool OrderGestureOmitted
        {
            get => HasFlag(64);
            private set => SetFlag(64, value);
        }

        internal bool InstallsGuardPresentationOn(int channel) =>
            channel == GuardActionChannel
            && ((HasHeldGuardInput && GuardActionIsDefending && !GuardActionIsReaction)
                || (DrivesMountedReaction && !HasHeldGuardInput));

        internal bool HasActionSnapshot(int channel) =>
            channel >= 0 && channel <= 1 && !UsesFootLocomotion(channel)
            && (!UsesNativeGuardPose || GuardActionChannel != channel)
            && (channel != 1 || !OrderGestureOmitted);

        internal ActionIndexCache? GetActionSnapshot(int channel)
        {
            if (!HasActionSnapshot(channel)) return null;
            return new ActionIndexCache(channel == 0 ? Action0Index : Action1Index);
        }

        private bool HasFlag(byte flag) =>
            (StateFlags & flag) != 0;

        private void SetFlag(
            byte flag,
            bool enabled)
        {
            StateFlags = enabled
                ? (byte)(StateFlags | flag)
                : (byte)(StateFlags & ~flag);
        }

        internal Agent.MovementControlFlag DefendFlags =>
            GetDefendMovementFlags((Agent.MovementControlFlag)MovementFlag);
        internal Agent.GuardMode GuardMode => FromWireGuardState(GuardState);
        internal bool HasHeldGuardInput => IsGuardInputHeld(DefendFlags, GuardMode);
        internal bool DrivesMountedReaction => IsPlayerControlled && GuardActionIsReaction && IsMounted
            && GuardPresentationChannel is 0 or 1;
    }
}
