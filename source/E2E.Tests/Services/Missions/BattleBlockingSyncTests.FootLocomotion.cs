using Common.PacketHandlers;
using Common.Serialization;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using HarmonyLib;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using System;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace E2E.Tests.Services.Missions;

public partial class BattleBlockingSyncTests
{
    private const int WalkForward = 1001;
    private const int Idle = 1002;
    private const int Turn = 1003;
    private const int WalkWithWeapon = 1004;
    private const int CombatPose = 1500;
    private const int LeftGuardPose = 202;
    private const float WalkCycleProgress = 0.4f;
    private const float OwnerWalkCycleProgress = 0.7f;
    private const float GuardReleaseBlendPeriod = 0.4f;
    private const float FootReleaseBlendPeriod = -0.2f;
    private const int FootReleaseAttempts = 3;
    private const Agent.MovementControlFlag LeftGuardFlags =
        Agent.MovementControlFlag.DefendLeft | Agent.MovementControlFlag.DefendBlock;

    [Fact]
    public void GuardUpdate_KeepsObserverWalkCycleAndMovement()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) =>
            {
                SetFootAction(mirror, 0, Turn, Agent.ActionCodeType.Other);
                SetLeftGuardPose(mirror, LeftGuardPose);
                handler.PollActionsAfterNativeTick();
                SetFootAction(mirror, 0, WalkWithWeapon, Agent.ActionCodeType.Other);
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var packet = Assert.Single(packets);
                Assert.Equal(Agent.GuardMode.Left, Assert.Single(packet.Actions).GuardMode);
                context.Component.AgentActionHandler.HandlePacket(null, packet);
                Assert.Equal(WalkForward, agent.GetCurrentAction(0).Index);
                Assert.Equal(WalkCycleProgress, agent.GetCurrentActionProgress(0));
                Assert.Equal(Agent.MovementControlFlag.Forward | LeftGuardFlags, mirror.MovementFlags);
            }, expectedDefendFlags: LeftGuardFlags);
    }

    [Fact]
    public void FootRelease_OmittedGuardKeepsPendingAttackRelease_ThenRearmsGuard()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) =>
            {
                SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.ReadyMelee);
                handler.PollActionsAfterNativeTick();
                SetFootAction(mirror, 1, -1, Agent.ActionCodeType.Other);
                mirror.MovementFlags |= LeftGuardFlags;
                mirror.GuardMode = Agent.GuardMode.Left;
                handler.PollActionsAfterNativeTick();
                SetLeftGuardPose(mirror, LeftGuardPose);
                mirror.CrouchMode = true;
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(3, packets.Length);
                handler.HandlePacket(null, packets[0]);
                int installed = mirror.SetActionChannelCalls;
                // Keep the attack type active so the first release is rejected and remains pending.
                mirror.Action1CodeType = Agent.ActionCodeType.ReadyMelee;
                mirror.SetActionChannelResult = false;
                handler.HandlePacket(null, packets[1]);
                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
                mirror.SetActionChannelResult = true;
                Assert.True(Assert.Single(packets[2].Actions).UsesNativeGuardPose);
                handler.HandlePacket(null, packets[2]);
                handler.ApplyRemoteGuardStates();
                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(0, mirror.SetWeaponGuardCalls);

                handler.ReplayRemoteGuardReactions();
                Assert.Equal(-1, agent.GetCurrentAction(1).Index);
                // Native movement has resumed, so the retained guard can rearm on the next apply.
                mirror.Action1CodeType = Agent.ActionCodeType.Idle;
                handler.ApplyRemoteGuardStates();
                Assert.Equal(Agent.GuardMode.Left, mirror.GuardMode);
                Assert.Equal(1, mirror.SetWeaponGuardCalls);
            }, expectedDefendFlags: LeftGuardFlags);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FootRelease_ExitReturnsChannelToMovement(int channel)
    {
        RunFootActionDelivery(channel,
            (handler, mirror) =>
            {
                SetFootAction(mirror, channel, CombatPose, Agent.ActionCodeType.ReadyMelee);
                handler.PollActionsAfterNativeTick();
                SetFootAction(mirror, channel, WalkForward, Agent.ActionCodeType.Other);
                handler.PollActionsAfterNativeTick();
                // An unchanged tick after the release must not send again.
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(2, packets.Length);
                int installed = InstallFootPoseRequiringIgnorePriority(handler, mirror, packets[0], channel);
                handler.HandlePacket(null, packets[1]);

                Assert.Equal(-1, agent.GetCurrentAction(channel).Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
                Assert.Equal(FootReleaseBlendPeriod, mirror.LastSetActionBlendInPeriod);
            });
    }

    private static int InstallFootPoseRequiringIgnorePriority(
        IAgentActionHandler handler, MirrorAgent mirror, AgentActionPacket packet, int channel = 1)
    {
        handler.HandlePacket(null, packet);
        Assert.Equal(CombatPose, channel == 0 ? mirror.Action0Index : mirror.Action1Index);
        mirror.RejectSetActionChannelWithoutIgnorePriority = true;
        return mirror.SetActionChannelCalls;
    }

    private static void PlayUntypedPoseAndExit(IAgentActionHandler handler, MirrorAgent mirror)
    {
        // The untyped pose rides with the stance change and needs its own release on exit.
        SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.Other);
        mirror.CrouchMode = true;
        handler.PollActionsAfterNativeTick();
        SetFootAction(mirror, 1, WalkForward, Agent.ActionCodeType.Other);
        handler.PollActionsAfterNativeTick();
    }

    private static int RejectFootRelease(IAgentActionHandler handler, MirrorAgent mirror, AgentActionPacket[] packets)
    {
        int installed = InstallFootPoseRequiringIgnorePriority(handler, mirror, packets[0]);
        mirror.SetActionChannelResult = false;
        handler.HandlePacket(null, packets[1]);
        Assert.Equal(CombatPose, mirror.Action1Index);
        Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
        mirror.SetActionChannelResult = true;
        return installed;
    }

    [Fact]
    public void FootRelease_RejectedRelease_RetriesOnNextNativeTick()
    {
        RunFootActionDelivery(combatChannel: 1, PlayUntypedPoseAndExit,
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(2, packets.Length);
                int installed = RejectFootRelease(handler, mirror, packets);
                handler.ReplayRemoteGuardReactions();

                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + 2, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void FootRelease_NewerExplicitSnapshot_CancelsPendingRelease()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) =>
            {
                PlayUntypedPoseAndExit(handler, mirror);
                SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.Other);
                mirror.CrouchMode = false;
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(3, packets.Length);
                int installed = RejectFootRelease(handler, mirror, packets);
                handler.HandlePacket(null, packets[2]);
                handler.ReplayRemoteGuardReactions();

                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void FootRelease_AuthorityTransfer_CancelsPendingRelease()
    {
        RunFootActionDelivery(combatChannel: 1, PlayUntypedPoseAndExit,
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(2, packets.Length);
                int installed = RejectFootRelease(handler, mirror, packets);
                Assert.True(context.Registry.TryTransferAuthority("new-owner", Assert.Single(packets[0].AgentIds)));
                handler.ReplayRemoteGuardReactions();

                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void FootRelease_RepeatedSnapshots_DoNotRestartRetries()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) =>
            {
                PlayUntypedPoseAndExit(handler, mirror);
                mirror.CrouchMode = false;
                handler.PollActionsAfterNativeTick();
                mirror.CrouchMode = true;
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(4, packets.Length);
                int installed = RejectFootRelease(handler, mirror, packets);
                handler.HandlePacket(null, packets[2]);
                handler.HandlePacket(null, packets[3]);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);

                handler.ReplayRemoteGuardReactions();
                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + 2, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void FootRelease_StopsAfterMaxAttempts_NextExitRestarts()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) =>
            {
                PlayUntypedPoseAndExit(handler, mirror);
                mirror.CrouchMode = false;
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(3, packets.Length);
                int installed = InstallFootPoseRequiringIgnorePriority(handler, mirror, packets[0]);
                mirror.SetActionChannelResult = false;
                handler.HandlePacket(null, packets[1]);
                for (int tick = 0; tick < FootReleaseAttempts + 2; tick++)
                    handler.ReplayRemoteGuardReactions();
                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(installed + FootReleaseAttempts, mirror.SetActionChannelCalls);

                mirror.SetActionChannelResult = true;
                handler.HandlePacket(null, packets[2]);
                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + FootReleaseAttempts + 1, mirror.SetActionChannelCalls);
            });
    }

    private static void PlayAttackThenChangeStance(IAgentActionHandler handler, MirrorAgent mirror)
    {
        SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.ReadyMelee);
        handler.PollActionsAfterNativeTick();
        PlayCrouchExitAndStand(handler, mirror);
    }

    private static void PlayGuardThenChangeStance(IAgentActionHandler handler, MirrorAgent mirror,
        Agent.ActionCodeType pose = Agent.ActionCodeType.DefendLeft1h)
    {
        SetFootAction(mirror, 1, CombatPose, pose);
        mirror.MovementFlags |= LeftGuardFlags;
        mirror.GuardMode = Agent.GuardMode.Left;
        handler.PollActionsAfterNativeTick();
        mirror.MovementFlags = Agent.MovementControlFlag.Forward;
        mirror.GuardMode = Agent.GuardMode.None;
        PlayCrouchExitAndStand(handler, mirror);
    }

    private static void PlayCrouchExitAndStand(IAgentActionHandler handler, MirrorAgent mirror)
    {
        SetFootAction(mirror, 1, WalkForward, Agent.ActionCodeType.Other);
        mirror.CrouchMode = true;
        handler.PollActionsAfterNativeTick();
        mirror.CrouchMode = false;
        handler.PollActionsAfterNativeTick();
    }

    private static int InstallBeforeStanceChange(IAgentActionHandler handler, MirrorAgent mirror, AgentActionPacket[] packets)
    {
        Assert.Equal(3, packets.Length);
        Assert.True(Assert.Single(packets[1].Actions).CrouchMode);
        Assert.False(Assert.Single(packets[2].Actions).CrouchMode);
        int installed = InstallFootPoseRequiringIgnorePriority(handler, mirror, packets[0]);
        mirror.EventControlFlags = Agent.EventControlFlag.Kick;
        mirror.ScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
        return installed;
    }

    [Fact]
    public void FootStance_OvertakenCrouchExit_KeepsTheNewerStand()
    {
        RunFootActionDelivery(combatChannel: 1, PlayAttackThenChangeStance,
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                int installed = InstallBeforeStanceChange(handler, mirror, packets);
                mirror.CrouchMode = true;
                mirror.ScriptedFlags |= Agent.AIScriptedFrameFlags.Crouch;

                // A direct update can overtake the exit sent through the relay.
                handler.HandlePacket(null, packets[2]);
                handler.HandlePacket(null, packets[1]);
                ApplyStandingExit(handler, mirror);
                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void FootStance_StandBeforeNativeTick_CancelsTheQueuedCrouch()
    {
        RunFootActionDelivery(combatChannel: 1, PlayAttackThenChangeStance,
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                int installed = InstallBeforeStanceChange(handler, mirror, packets);
                handler.HandlePacket(null, packets[1]);
                handler.RefreshRemoteGuardStatesAfterMovement();
                Assert.Equal(Agent.AIScriptedFrameFlags.NoAttack | Agent.AIScriptedFrameFlags.Crouch, mirror.ScriptedFlags);
                Assert.Equal(Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Kick, mirror.EventControlFlags);

                handler.HandlePacket(null, packets[2]);
                handler.ApplyRemoteGuardStates();
                handler.RefreshRemoteGuardStatesAfterMovement();
                Assert.Equal(Agent.AIScriptedFrameFlags.NoAttack, mirror.ScriptedFlags);
                Assert.Equal(Agent.EventControlFlag.Kick, mirror.EventControlFlags);
                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
            });
    }

    private static int BufferFootExit(IAgentActionHandler handler, MirrorAgent mirror, AgentActionPacket[] packets)
    {
        int installed = InstallBeforeStanceChange(handler, mirror, packets);
        mirror.CrouchMode = true;
        mirror.ScriptedFlags |= Agent.AIScriptedFrameFlags.Crouch;
        mirror.IsActive = false;
        handler.HandlePacket(null, packets[1]);
        handler.HandlePacket(null, packets[2]);
        Assert.Equal(CombatPose, mirror.Action1Index);
        mirror.IsActive = true;
        return installed;
    }

    private static void ApplyStandingExit(IAgentActionHandler handler, MirrorAgent mirror)
    {
        handler.ApplyRemoteGuardStates();
        handler.RefreshRemoteGuardStatesAfterMovement();
        Assert.Equal(Agent.AIScriptedFrameFlags.NoAttack, mirror.ScriptedFlags);
        Assert.Equal(Agent.EventControlFlag.Kick | Agent.EventControlFlag.Stand, mirror.EventControlFlags);
    }

    [Fact]
    public void BufferedFootExit_ReleasesTheInstalledAttack()
    {
        RunFootActionDelivery(combatChannel: 1, PlayAttackThenChangeStance,
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                int installed = BufferFootExit(handler, mirror, packets);
                ApplyStandingExit(handler, mirror);
                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void BufferedFootExit_PreservesResumedNativeAction()
    {
        RunFootActionDelivery(combatChannel: 1, PlayAttackThenChangeStance,
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                int installed = BufferFootExit(handler, mirror, packets);
                SetFootAction(mirror, 1, Idle, Agent.ActionCodeType.Idle);
                ApplyStandingExit(handler, mirror);
                Assert.Equal(Idle, mirror.Action1Index);
                Assert.Equal(installed, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void BufferedFootExit_PreservesRestartedGuardReaction()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) => PlayGuardThenChangeStance(handler, mirror, Agent.ActionCodeType.BlockedMelee),
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                var reaction = Assert.Single(packets[0].Actions);
                Assert.True(reaction.GuardActionIsReaction);
                Assert.Equal(LeftGuardFlags, reaction.DefendFlags);
                Assert.Equal(1, reaction.GuardActionChannel);
                int installed = BufferFootExit(handler, mirror, packets);
                SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.BlockedMelee, progress: 0.6f);
                ApplyStandingExit(handler, mirror);
                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(0.6f, mirror.Action1Progress);
                Assert.Equal(installed, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void BufferedFootExit_PreservesDefendParry()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) => PlayGuardThenChangeStance(handler, mirror),
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                int installed = BufferFootExit(handler, mirror, packets);
                SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.DefendLeft1h, progress: 0.6f);
                mirror.Action1Stage = Agent.ActionStage.DefendParry;
                ApplyStandingExit(handler, mirror);
                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(0.6f, mirror.Action1Progress);
                Assert.Equal(installed, mirror.SetActionChannelCalls);
            });
    }

    [Fact]
    public void BufferedFootExit_RejectedGuardRelease_RetriesWithGuardBlend()
    {
        RunFootActionDelivery(combatChannel: 1,
            (handler, mirror) => PlayGuardThenChangeStance(handler, mirror),
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                var guard = Assert.Single(packets[0].Actions);
                Assert.Equal(LeftGuardFlags, guard.DefendFlags);
                Assert.False(guard.GuardActionIsReaction);
                Assert.Equal(1, guard.GuardActionChannel);
                int installed = BufferFootExit(handler, mirror, packets);
                mirror.SetActionChannelResult = false;
                ApplyStandingExit(handler, mirror);
                Assert.Equal(CombatPose, mirror.Action1Index);
                Assert.Equal(installed + 1, mirror.SetActionChannelCalls);

                mirror.SetActionChannelResult = true;
                handler.ReplayRemoteGuardReactions();
                Assert.Equal(GuardReleaseBlendPeriod, mirror.LastSetActionBlendInPeriod);
                Assert.Equal(-1, mirror.Action1Index);
                Assert.Equal(installed + 2, mirror.SetActionChannelCalls);
            });
    }

    private void RunFootActionDelivery(
        int combatChannel,
        Action<IAgentActionHandler, MirrorAgent> playOwner,
        Action<BlockingSyncContext, Agent, MirrorAgent, AgentActionPacket[]> checkObserver,
        Agent.MovementControlFlag expectedDefendFlags = Agent.MovementControlFlag.None)
    {
        int nativeChannel = 1 - combatChannel;
        using var fixture = new MissionEngineFixture();
        EnvironmentInstance owner = Clients.First();
        EnvironmentInstance observer = Clients.Last();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");
        var agentId = Guid.NewGuid();
        byte[][] payloads = Array.Empty<byte[]>();
        var harmony = new Harmony($"{nameof(RunFootActionDelivery)}.{Guid.NewGuid()}");
        var target = AccessTools.Method(typeof(AgentActionData), "GetActionNameWithCode");
        harmony.Patch(target, postfix: new HarmonyMethod(
            typeof(BattleBlockingSyncTests), nameof(ReadBattleActionName)));
        try
        {
            owner.Call(() =>
            {
                var context = new BlockingSyncContext(fixture, owner);
                SpawnRegisteredAgent(context, "owner", agentId, AgentControllerType.Player, out MirrorAgent mirror);
                SetFootAction(mirror, nativeChannel, WalkForward, Agent.ActionCodeType.Other, progress: OwnerWalkCycleProgress);
                mirror.MovementFlags = Agent.MovementControlFlag.Forward;
                playOwner(context.Component.AgentActionHandler, mirror);
                payloads = context.Network.SerializedPacketSends
                    .Where(send => send.Packet is AgentActionPacket)
                    .Select(send => send.Payload)
                    .ToArray();
            });

            observer.Call(() =>
            {
                var context = new BlockingSyncContext(fixture, observer);
                Agent agent = SpawnRegisteredAgent(context, "owner", agentId, AgentControllerType.None, out MirrorAgent mirror);
                SetFootAction(mirror, nativeChannel, WalkForward, Agent.ActionCodeType.Other, progress: WalkCycleProgress);
                mirror.MovementFlags = Agent.MovementControlFlag.Forward;
                var serializer = observer.Resolve<ICommonSerializer>();
                AgentActionPacket[] packets = payloads
                    .Select(bytes => Assert.IsType<AgentActionPacket>(serializer.Deserialize<IPacket>(bytes)))
                    .ToArray();

                Assert.NotEmpty(packets);
                AgentActionData attack = Assert.Single(packets[0].Actions);
                Assert.Null(attack.GetActionSnapshot(nativeChannel));
                Assert.Equal(0f, nativeChannel == 0 ? attack.Action0Progress : attack.Action1Progress);
                Assert.Equal((uint)attack.DefendFlags, attack.MovementFlag);
                checkObserver(context, agent, mirror, packets);
                Assert.Equal(WalkForward, agent.GetCurrentAction(nativeChannel).Index);
                Assert.Equal(WalkCycleProgress, agent.GetCurrentActionProgress(nativeChannel));
                Assert.Equal(Agent.MovementControlFlag.Forward | expectedDefendFlags, mirror.MovementFlags);
            });
        }
        finally
        {
            harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
        }
    }

    private static void SetFootAction(MirrorAgent mirror, int channel, int index, Agent.ActionCodeType type, float progress = 0f)
    {
        if (channel == 0)
        {
            mirror.Action0Index = index;
            mirror.Action0CodeType = type;
            mirror.Action0Progress = progress;
        }
        else
        {
            mirror.Action1Index = index;
            mirror.Action1CodeType = type;
            mirror.Action1Progress = progress;
        }
    }

    [Fact]
    public void FootCatchUp_QueuesCrouchAndReleasesTheUnicastOnlyPose()
    {
        using var fixture = new MissionEngineFixture();
        EnvironmentInstance owner = Clients.First();
        EnvironmentInstance observer = Clients.Last();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "joiner");
        var agentId = Guid.NewGuid();
        byte[][] payloads = Array.Empty<byte[]>();
        owner.Call(() =>
        {
            var context = new BlockingSyncContext(fixture, owner);
            SpawnRegisteredAgent(context, "owner", agentId, AgentControllerType.Player, out MirrorAgent mirror);
            mirror.Action0Index = WalkForward;
            mirror.Action0CodeType = Agent.ActionCodeType.Idle;
            mirror.CrouchMode = true;
            mirror.EventControlFlags = Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Kick;
            var handler = context.Component.AgentActionHandler;
            handler.PollActionsAfterNativeTick();
            context.Network.SerializedPacketSends.Clear();

            SetFootAction(mirror, 1, CombatPose, Agent.ActionCodeType.Other);
            handler.CatchUpJoiner("joiner");
            Assert.Equal("joiner", Assert.Single(context.Network.SerializedPacketSends).ControllerId);

            SetFootAction(mirror, 1, -1, Agent.ActionCodeType.Other);
            handler.PollActionsAfterNativeTick();
            payloads = context.Network.SerializedPacketSends.Select(send => send.Payload).ToArray();
            Assert.Equal(2, payloads.Length);
        });

        observer.Call(() =>
        {
            var context = new BlockingSyncContext(fixture, observer);
            SpawnRegisteredAgent(context, "owner", agentId, AgentControllerType.None, out MirrorAgent mirror);
            mirror.Action0Index = Idle;
            var serializer = observer.Resolve<ICommonSerializer>();
            var catchUp = Assert.IsType<AgentActionPacket>(serializer.Deserialize<IPacket>(payloads[0]));
            var release = Assert.IsType<AgentActionPacket>(serializer.Deserialize<IPacket>(payloads[1]));

            var handler = context.Component.AgentActionHandler;
            mirror.ScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
            Assert.Equal((uint)Agent.EventControlFlag.Kick, Assert.Single(catchUp.Actions).EventFlag);
            handler.HandlePacket(null, catchUp);
            handler.RefreshRemoteGuardStatesAfterMovement();

            var crouchFlags = Agent.AIScriptedFrameFlags.NoAttack | Agent.AIScriptedFrameFlags.Crouch;
            Assert.Equal(crouchFlags, mirror.ScriptedFlags);
            Assert.Equal(Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Kick, mirror.EventControlFlags);
            Assert.Equal(CombatPose, mirror.Action1Index);

            // Account for native consumption of the stance event on a headless puppet.
            mirror.CrouchMode = true;
            mirror.EventControlFlags &= ~Agent.EventControlFlag.Crouch;
            handler.HandlePacket(null, release);
            handler.RefreshRemoteGuardStatesAfterMovement();
            Assert.Equal(crouchFlags, mirror.ScriptedFlags);
            Assert.Equal(Agent.EventControlFlag.Kick, mirror.EventControlFlags);
            Assert.Equal(-1, mirror.Action1Index);
            Assert.Equal(Idle, mirror.Action0Index);
            Assert.Equal(2, mirror.SetActionChannelCalls);
        });
    }
}
