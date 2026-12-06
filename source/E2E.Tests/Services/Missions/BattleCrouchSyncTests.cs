using Common;
using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Packets;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises crouch changes through the serialized battle action stream.</summary>
public class BattleCrouchSyncTests : MissionTestEnvironment
{
    public BattleCrouchSyncTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CrouchAndStandWithoutAnActionChangeReachTheObserver(bool dismountArrivesLate, bool waterExitArrivesLate)
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var observer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(observer, "observer");
        var agentId = Guid.NewGuid();
        const string battleId = "crouch-test";
        ICoopMissionComponent ownerComponent = null!;
        ICoopMissionComponent observerComponent = null!;
        MirrorAgent ownerMirror = null!;
        MirrorAgent puppetMirror = null!;

        observer.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, observer, battleId);
            observerComponent = observer.Resolve<ICoopMissionComponent>();
            observer.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("owner", battleId));
            Agent puppet = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
            if (dismountArrivesLate) mission.SpawnMount(puppet);
            Assert.True(observerComponent.AgentRegistry.TryRegisterAgent("owner", agentId, puppet));
            Assert.True(AgentMirror.TryGet(puppet, out puppetMirror));
            puppetMirror.IsInWater = waterExitArrivesLate;
            puppetMirror.ScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
            if (!dismountArrivesLate)
                observerComponent.AgentMovementHandler.Interpolator.SetRiderTarget(
                    puppet, new global::Missions.Agents.Packets.AgentData(puppet));
        });
        owner.Call(() =>
        {
            var mission = CreateConnectedMission(fixture, owner, battleId);
            ownerComponent = owner.Resolve<ICoopMissionComponent>();
            owner.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("observer", battleId));
            Agent player = mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.Player));
            Assert.True(ownerComponent.AgentRegistry.TryRegisterAgent("owner", agentId, player));
            Assert.True(AgentMirror.TryGet(player, out ownerMirror));
            ownerComponent.AgentActionHandler.PollActionsAfterNativeTick();
        });

        const Agent.EventControlFlag walk = Agent.EventControlFlag.Walk;
        PublishStance(crouching: true, walk | Agent.EventControlFlag.Crouch);
        if (dismountArrivesLate || waterExitArrivesLate)
        {
            AssertPuppetStance(crouching: false, walk);
            if (dismountArrivesLate)
            {
                owner.Call(() =>
                {
                    ownerComponent.AgentMovementHandler.PollMovement(0f);
                    Assert.Single(owner.Resolve<MockBattleNetwork>().NetworkSentPackets.GetPackets<MovementPacket>());
                });
            }
            else
            {
                observer.Call(() => puppetMirror.IsInWater = false);
            }

            observer.Call(() =>
            {
                GameThread.Run(() => { }, blocking: true);
                Assert.Null(puppetMirror.MountAgent);
            });
        }

        AssertPuppetStance(crouching: true, walk | Agent.EventControlFlag.Crouch);
        observer.Call(() => puppetMirror.EventControlFlags &= ~Agent.EventControlFlag.Crouch);
        AssertPuppetStance(crouching: true, walk);

        PublishStance(crouching: false);
        AssertPuppetStance(crouching: false, walk);
        observer.Call(() =>
        {
            observerComponent.AgentMovementHandler.Interpolator.Tick(1f / 60f);
            Assert.Equal(AgentMovementLockedState.FrameLocked, puppetMirror.MovementLockedState);
        });

        PublishStance(crouching: true);
        AssertPuppetStance(crouching: true, walk | Agent.EventControlFlag.Crouch);
        observer.Call(() =>
        {
            // The headless agent does not run the native tick that consumes this event.
            puppetMirror.CrouchMode = true;
            puppetMirror.EventControlFlags = Agent.EventControlFlag.None;
        });
        if (!dismountArrivesLate && !waterExitArrivesLate)
            VerifyCrouchWalk();

        PublishStance(crouching: false);
        AssertPuppetStance(crouching: false, Agent.EventControlFlag.Stand);

        void VerifyCrouchWalk()
        {
            const float stepSeconds = 0.25f;
            const int steps = 8;
            var velocity = new Vec3(1.5f, 0f, 0f);
            Vec3 start = default;
            int teleports = 0;
            observer.Call(() =>
            {
                start = puppetMirror.Position;
                teleports = puppetMirror.TeleportToPositionCalls;
            });

            for (int step = 0; step < steps; step++)
            {
                owner.Call(() =>
                {
                    ownerMirror.MovementDirection = velocity.AsVec2.Normalized();
                    ownerMirror.RealGlobalVelocity = velocity;
                    ownerMirror.InputVector = new Vec2(0f, 1f);
                    ownerMirror.MovementFlags = Agent.MovementControlFlag.Forward;
                    ownerMirror.Position += velocity * stepSeconds;
                    ownerComponent.AgentMovementHandler.PollMovement(stepSeconds);
                });
                observer.Call(() =>
                {
                    GameThread.Run(() => { }, blocking: true);
                    observerComponent.AgentMovementHandler.Interpolator.Tick(stepSeconds);
                    observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement();

                    Assert.True(puppetMirror.CrouchMode);
                    Assert.Equal(AgentMovementLockedState.None, puppetMirror.MovementLockedState);
                    Assert.True(puppetMirror.MovementFlags.HasFlag(Agent.MovementControlFlag.Forward));
                    // Advance the headless puppet using the replicated direction and throttle.
                    float speed = puppetMirror.InputVector.y * puppetMirror.MaximumForwardUnlimitedSpeed;
                    Vec2 direction = puppetMirror.MovementDirection;
                    puppetMirror.Position += new Vec3(direction.x, direction.y, 0f) * (speed * stepSeconds);
                });
            }

            observer.Call(() =>
            {
                Vec3 expected = start + velocity * (stepSeconds * steps);
                Assert.InRange(puppetMirror.Position.Distance(expected), 0f, 0.1f);
                Assert.Equal(teleports, puppetMirror.TeleportToPositionCalls);
            });
        }

        void PublishStance(bool crouching, Agent.EventControlFlag inputs = Agent.EventControlFlag.None)
        {
            owner.Call(() =>
            {
                var sent = owner.Resolve<MockBattleNetwork>().NetworkSentPackets;
                sent.Packets.Clear();
                ownerMirror.CrouchMode = crouching;
                ownerMirror.EventControlFlags = inputs;
                var actions = ownerComponent.AgentActionHandler;
                actions.PollActionsAfterNativeTick();
                actions.PollActionsAfterNativeTick();
                AgentActionData snapshot = Assert.Single(Assert.Single(sent.GetPackets<AgentActionPacket>()).Actions);
                Assert.Equal(crouching, snapshot.CrouchMode);
                Assert.Equal(0u, snapshot.EventFlag & (uint)(Agent.EventControlFlag.Crouch | Agent.EventControlFlag.Stand));
            });
        }

        void AssertPuppetStance(bool crouching, Agent.EventControlFlag expectedEvents) =>
            observer.Call(() =>
            {
                GameThread.Run(() => { }, blocking: true);
                observerComponent.AgentMovementHandler.Interpolator.Tick(1f / 60f);
                observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement();

                if (crouching)
                    Assert.Equal(AgentMovementLockedState.None, puppetMirror.MovementLockedState);
                Agent.AIScriptedFrameFlags expectedScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
                if (crouching) expectedScriptedFlags |= Agent.AIScriptedFrameFlags.Crouch;
                Assert.Equal(expectedScriptedFlags, puppetMirror.ScriptedFlags);
                Assert.Equal(expectedEvents, puppetMirror.EventControlFlags);
            });
    }
}
