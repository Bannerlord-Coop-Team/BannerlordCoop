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
    private const Agent.MovementControlFlag LeftGuardFlags =
        Agent.MovementControlFlag.DefendLeft | Agent.MovementControlFlag.DefendBlock;

    [Fact]
    public void FootActionPackets_TurningThenWalkingWithGuardHeld_SendsOnlyTheGuard()
    {
        RunFootActionDelivery(1,
            (handler, mirror) =>
            {
                SetFootAction(mirror, 0, 1003, Agent.ActionCodeType.Other);
                SetLeftGuardPose(mirror, 202);
                handler.PollActionsAfterNativeTick();
                SetFootAction(mirror, 0, 1004, Agent.ActionCodeType.Other);
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var packet = Assert.Single(packets);
                Assert.Equal(Agent.GuardMode.Left, Assert.Single(packet.Actions).GuardMode);
                context.Component.AgentActionHandler.HandlePacket(null, packet);
            }, LeftGuardFlags);
    }

    [Fact]
    public void FootActionPackets_OmittedGuardKeepsThePendingAttackRelease()
    {
        RunFootActionDelivery(1,
            (handler, mirror) =>
            {
                SetFootAction(mirror, 1, 1500, Agent.ActionCodeType.ReadyMelee);
                handler.PollActionsAfterNativeTick();
                SetFootAction(mirror, 1, -1, Agent.ActionCodeType.Other);
                mirror.MovementFlags |= LeftGuardFlags;
                mirror.GuardMode = Agent.GuardMode.Left;
                handler.PollActionsAfterNativeTick();
                SetLeftGuardPose(mirror, 202);
                mirror.CrouchMode = true;
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(3, packets.Length);
                handler.HandlePacket(null, packets[0]);
                mirror.Action1CodeType = Agent.ActionCodeType.ReadyMelee;
                mirror.SetActionChannelResult = false;
                handler.HandlePacket(null, packets[1]);
                mirror.SetActionChannelResult = true;
                Assert.True(Assert.Single(packets[2].Actions).UsesNativeGuardPose);
                handler.HandlePacket(null, packets[2]);
                handler.ApplyRemoteGuardStates();
                Assert.Equal(1500, mirror.Action1Index);
                Assert.Equal(0, mirror.SetWeaponGuardCalls);

                handler.ReplayRemoteGuardReactions();
                Assert.Equal(-1, agent.GetCurrentAction(1).Index);
                mirror.Action1CodeType = Agent.ActionCodeType.Idle;
                handler.ApplyRemoteGuardStates();
                Assert.Equal(Agent.GuardMode.Left, mirror.GuardMode);
                Assert.Equal(1, mirror.SetWeaponGuardCalls);
            }, LeftGuardFlags);
    }

    public enum FootReleaseInterruption
    {
        None,
        RejectedUntilNativeTick,
        NewerExplicitSnapshot,
        NewAuthority,
        RepeatedNativeSnapshots,
        ExhaustedRetries,
    }

    [Theory]
    [InlineData(0, Agent.ActionCodeType.ReadyMelee, FootReleaseInterruption.None)]
    [InlineData(1, Agent.ActionCodeType.Other, FootReleaseInterruption.RejectedUntilNativeTick)]
    [InlineData(1, Agent.ActionCodeType.Other, FootReleaseInterruption.NewerExplicitSnapshot)]
    [InlineData(1, Agent.ActionCodeType.Other, FootReleaseInterruption.NewAuthority)]
    [InlineData(1, Agent.ActionCodeType.Other, FootReleaseInterruption.RepeatedNativeSnapshots)]
    [InlineData(1, Agent.ActionCodeType.Other, FootReleaseInterruption.ExhaustedRetries)]
    public void FootActionPackets_ReturnChannelToMovementAfterTheExit(
        int combatChannel, Agent.ActionCodeType poseType, FootReleaseInterruption interruption)
    {
        bool rejectRelease = interruption != FootReleaseInterruption.None;
        bool superseded = interruption == FootReleaseInterruption.NewerExplicitSnapshot;
        bool transferred = interruption == FootReleaseInterruption.NewAuthority;
        bool repeatedSnapshots = interruption == FootReleaseInterruption.RepeatedNativeSnapshots;
        bool exhaustsRetries = interruption == FootReleaseInterruption.ExhaustedRetries;
        RunFootActionDelivery(combatChannel,
            (handler, mirror) =>
            {
                // The untyped pose rides with the stance change and must get its own handoff on exit.
                SetFootAction(mirror, combatChannel, 1500, poseType);
                mirror.CrouchMode = poseType == Agent.ActionCodeType.Other;
                handler.PollActionsAfterNativeTick();

                SetFootAction(mirror, combatChannel, 1001, Agent.ActionCodeType.Other);
                handler.PollActionsAfterNativeTick();

                if (superseded)
                {
                    SetFootAction(mirror, combatChannel, 1500, poseType);
                    mirror.CrouchMode = false;
                    handler.PollActionsAfterNativeTick();
                }
                if (repeatedSnapshots || exhaustsRetries)
                {
                    mirror.CrouchMode = false;
                    handler.PollActionsAfterNativeTick();
                }
                if (repeatedSnapshots)
                {
                    mirror.CrouchMode = true;
                    handler.PollActionsAfterNativeTick();
                }
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(repeatedSnapshots ? 4 : superseded || exhaustsRetries ? 3 : 2, packets.Length);
                handler.HandlePacket(null, packets[0]);
                mirror.RejectSetActionChannelWithoutIgnorePriority = true;
                mirror.SetActionChannelResult = !rejectRelease;
                handler.HandlePacket(null, packets[1]);

                if (exhaustsRetries)
                {
                    for (int tick = 0; tick < 5; tick++)
                        handler.ReplayRemoteGuardReactions();
                    Assert.Equal(1500, agent.GetCurrentAction(combatChannel).Index);
                    Assert.Equal(4, mirror.SetActionChannelCalls);
                    mirror.SetActionChannelResult = true;
                    handler.HandlePacket(null, packets[2]);
                    Assert.Equal(-1, agent.GetCurrentAction(combatChannel).Index);
                    Assert.Equal(5, mirror.SetActionChannelCalls);
                    return;
                }

                if (rejectRelease)
                {
                    Assert.Equal(1500, agent.GetCurrentAction(combatChannel).Index);
                    if (repeatedSnapshots)
                    {
                        handler.HandlePacket(null, packets[2]);
                        handler.HandlePacket(null, packets[3]);
                    }
                    Assert.Equal(2, mirror.SetActionChannelCalls);
                    mirror.SetActionChannelResult = true;
                    if (superseded)
                        handler.HandlePacket(null, packets[2]);
                    if (transferred)
                        Assert.True(context.Registry.TryTransferAuthority("new-owner", Assert.Single(packets[0].AgentIds)));
                    handler.ReplayRemoteGuardReactions();
                }
                bool shouldRelease = !superseded && !transferred;
                Assert.Equal(shouldRelease ? -1 : 1500, agent.GetCurrentAction(combatChannel).Index);
                Assert.Equal(rejectRelease && shouldRelease ? 3 : 2, mirror.SetActionChannelCalls);
            });
    }

    public enum FootReleaseDelivery
    {
        Overtaken,
        CrouchAndStandBeforeNativeTick,
        Buffered,
        BufferedAfterNativeResumes,
        BufferedAfterGuardReactionRestarts,
        BufferedDuringDefendParry,
        BufferedGuardReleaseRejected,
    }

    [Theory]
    [InlineData(FootReleaseDelivery.Overtaken)]
    [InlineData(FootReleaseDelivery.CrouchAndStandBeforeNativeTick)]
    [InlineData(FootReleaseDelivery.Buffered)]
    [InlineData(FootReleaseDelivery.BufferedAfterNativeResumes)]
    [InlineData(FootReleaseDelivery.BufferedAfterGuardReactionRestarts)]
    [InlineData(FootReleaseDelivery.BufferedDuringDefendParry)]
    [InlineData(FootReleaseDelivery.BufferedGuardReleaseRejected)]
    public void FootActionPackets_LateExitPreservesCurrentStanceAndNativeActions(FootReleaseDelivery delivery)
    {
        bool retainsGuard = delivery is FootReleaseDelivery.BufferedAfterGuardReactionRestarts
            or FootReleaseDelivery.BufferedDuringDefendParry or FootReleaseDelivery.BufferedGuardReleaseRejected;
        RunFootActionDelivery(1,
            (handler, mirror) =>
            {
                var initialPose = delivery == FootReleaseDelivery.BufferedAfterGuardReactionRestarts
                    ? Agent.ActionCodeType.BlockedMelee
                    : retainsGuard ? Agent.ActionCodeType.DefendLeft1h : Agent.ActionCodeType.ReadyMelee;
                SetFootAction(mirror, 1, 1500, initialPose);
                if (retainsGuard)
                {
                    mirror.MovementFlags |= LeftGuardFlags;
                    mirror.GuardMode = Agent.GuardMode.Left;
                }
                handler.PollActionsAfterNativeTick();
                mirror.MovementFlags = Agent.MovementControlFlag.Forward;
                mirror.GuardMode = Agent.GuardMode.None;
                SetFootAction(mirror, 1, 1001, Agent.ActionCodeType.Other);
                mirror.CrouchMode = true;
                handler.PollActionsAfterNativeTick();
                mirror.CrouchMode = false;
                handler.PollActionsAfterNativeTick();
            },
            (context, agent, mirror, packets) =>
            {
                var handler = context.Component.AgentActionHandler;
                Assert.Equal(3, packets.Length);
                AgentActionPacket attackPacket = packets[0];
                AgentActionPacket crouchExitPacket = packets[1];
                AgentActionPacket standPacket = packets[2];
                AgentActionData initialAction = Assert.Single(attackPacket.Actions);
                Assert.Equal(retainsGuard ? LeftGuardFlags : Agent.MovementControlFlag.None, initialAction.DefendFlags);
                Assert.Equal(delivery == FootReleaseDelivery.BufferedAfterGuardReactionRestarts, initialAction.GuardActionIsReaction);
                if (retainsGuard)
                    Assert.Equal(1, initialAction.GuardActionChannel);
                handler.HandlePacket(null, attackPacket);
                mirror.RejectSetActionChannelWithoutIgnorePriority = true;

                mirror.EventControlFlags = Agent.EventControlFlag.Kick;
                bool nativeStillStanding = delivery == FootReleaseDelivery.CrouchAndStandBeforeNativeTick;
                mirror.CrouchMode = !nativeStillStanding;
                mirror.ScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
                if (!nativeStillStanding)
                    mirror.ScriptedFlags |= Agent.AIScriptedFrameFlags.Crouch;
                Assert.True(Assert.Single(crouchExitPacket.Actions).CrouchMode);
                Assert.False(Assert.Single(standPacket.Actions).CrouchMode);
                if (nativeStillStanding)
                {
                    handler.HandlePacket(null, crouchExitPacket);
                    handler.RefreshRemoteGuardStatesAfterMovement();
                    Assert.Equal(Agent.AIScriptedFrameFlags.NoAttack | Agent.AIScriptedFrameFlags.Crouch, mirror.ScriptedFlags);
                    Assert.Equal(Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Kick, mirror.EventControlFlags);
                    handler.HandlePacket(null, standPacket);
                }
                else if (delivery == FootReleaseDelivery.Overtaken)
                {
                    // A direct update can overtake the exit sent through the relay.
                    handler.HandlePacket(null, standPacket);
                    handler.HandlePacket(null, crouchExitPacket);
                }
                else
                {
                    mirror.IsActive = false;
                    handler.HandlePacket(null, crouchExitPacket);
                    handler.HandlePacket(null, standPacket);
                    Assert.Equal(1500, mirror.Action1Index);
                    mirror.IsActive = true;
                    if (delivery == FootReleaseDelivery.BufferedAfterNativeResumes)
                        SetFootAction(mirror, 1, 1002, Agent.ActionCodeType.Idle);
                    if (delivery == FootReleaseDelivery.BufferedAfterGuardReactionRestarts)
                        SetFootAction(mirror, 1, 1500, Agent.ActionCodeType.BlockedMelee, progress: 0.6f);
                    if (delivery == FootReleaseDelivery.BufferedDuringDefendParry)
                    {
                        SetFootAction(mirror, 1, 1500, Agent.ActionCodeType.DefendLeft1h, progress: 0.6f);
                        mirror.Action1Stage = Agent.ActionStage.DefendParry;
                    }
                }
                bool rejectsGuardRelease = delivery == FootReleaseDelivery.BufferedGuardReleaseRejected;
                mirror.SetActionChannelResult = !rejectsGuardRelease;
                handler.ApplyRemoteGuardStates();
                handler.RefreshRemoteGuardStatesAfterMovement();
                if (rejectsGuardRelease)
                {
                    Assert.Equal(1500, mirror.Action1Index);
                    Assert.Equal(2, mirror.SetActionChannelCalls);
                    mirror.SetActionChannelResult = true;
                    handler.ReplayRemoteGuardReactions();
                    Assert.Equal(0.4f, mirror.LastSetActionBlendInPeriod);
                }

                var (expectedAction, expectedWrites) = delivery switch
                {
                    FootReleaseDelivery.BufferedAfterNativeResumes => (1002, 1),
                    FootReleaseDelivery.BufferedAfterGuardReactionRestarts => (1500, 1),
                    FootReleaseDelivery.BufferedDuringDefendParry => (1500, 1),
                    FootReleaseDelivery.BufferedGuardReleaseRejected => (-1, 3),
                    _ => (-1, 2),
                };
                Assert.Equal(expectedAction, agent.GetCurrentAction(1).Index);
                if (expectedAction == 1500)
                    Assert.Equal(0.6f, mirror.Action1Progress);
                Assert.Equal(expectedWrites, mirror.SetActionChannelCalls);
                Assert.Equal(Agent.AIScriptedFrameFlags.NoAttack, mirror.ScriptedFlags);
                var expectedEvents = Agent.EventControlFlag.Kick;
                if (!nativeStillStanding)
                    expectedEvents |= Agent.EventControlFlag.Stand;
                Assert.Equal(expectedEvents, mirror.EventControlFlags);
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
                SetFootAction(mirror, nativeChannel, 1001, Agent.ActionCodeType.Other, progress: 0.7f);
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
                SetFootAction(mirror, nativeChannel, 1002, Agent.ActionCodeType.Idle, progress: 0.4f);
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
                Assert.Equal(1002, agent.GetCurrentAction(nativeChannel).Index);
                Assert.Equal(0.4f, agent.GetCurrentActionProgress(nativeChannel));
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
            mirror.Action0Index = 1001;
            mirror.Action0CodeType = Agent.ActionCodeType.Idle;
            mirror.CrouchMode = true;
            mirror.EventControlFlags = Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Kick;
            var handler = context.Component.AgentActionHandler;
            handler.PollActionsAfterNativeTick();
            context.Network.SerializedPacketSends.Clear();

            SetFootAction(mirror, 1, 1500, Agent.ActionCodeType.Other);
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
            mirror.Action0Index = 1002;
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
            Assert.Equal(1500, mirror.Action1Index);

            // Account for native consumption of the stance event on a headless puppet.
            mirror.CrouchMode = true;
            mirror.EventControlFlags &= ~Agent.EventControlFlag.Crouch;
            handler.HandlePacket(null, release);
            handler.RefreshRemoteGuardStatesAfterMovement();
            Assert.Equal(crouchFlags, mirror.ScriptedFlags);
            Assert.Equal(Agent.EventControlFlag.Kick, mirror.EventControlFlags);
            Assert.Equal(-1, mirror.Action1Index);
            Assert.Equal(1002, mirror.Action0Index);
            Assert.Equal(2, mirror.SetActionChannelCalls);
        });
    }
}
