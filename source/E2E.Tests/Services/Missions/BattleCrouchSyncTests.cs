using Common;
using Common.Messaging;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Packets;
using Missions.Messages;
using TaleWorlds.Core;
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
                observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement();
            });
        }

        AssertPuppetStance(crouching: true, walk | Agent.EventControlFlag.Crouch);
        observer.Call(() =>
        {
            // Model movement consuming the request before the native stance changes.
            puppetMirror.EventControlFlags &= ~Agent.EventControlFlag.Crouch;
            puppetMirror.ScriptedFlags &= ~Agent.AIScriptedFrameFlags.Crouch;
            observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement();
        });
        AssertPuppetStance(crouching: true, walk | Agent.EventControlFlag.Crouch);

        PublishStance(crouching: false);
        observer.Call(() => observerComponent.AgentActionHandler.RefreshRemoteGuardStatesAfterMovement());
        AssertPuppetStance(crouching: false, walk);

        PublishStance(crouching: true);
        AssertPuppetStance(crouching: true, walk | Agent.EventControlFlag.Crouch);
        observer.Call(() =>
        {
            // The headless agent does not run the native tick that consumes this event.
            puppetMirror.CrouchMode = true;
            puppetMirror.EventControlFlags = Agent.EventControlFlag.None;
        });
        PublishStance(crouching: false);
        AssertPuppetStance(crouching: false, Agent.EventControlFlag.Stand);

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
                Agent.AIScriptedFrameFlags expectedScriptedFlags = Agent.AIScriptedFrameFlags.NoAttack;
                if (crouching) expectedScriptedFlags |= Agent.AIScriptedFrameFlags.Crouch;
                Assert.Equal(expectedScriptedFlags, puppetMirror.ScriptedFlags);
                Assert.Equal(expectedEvents, puppetMirror.EventControlFlags);
            });
    }
}
