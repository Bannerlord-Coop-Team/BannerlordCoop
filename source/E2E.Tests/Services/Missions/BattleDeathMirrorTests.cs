using System;
using System.Collections.Concurrent;
using System.Linq;
using Common.Logging;
using Common.Messaging;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.UI.Patches;
using Missions;
using Missions.Agents;
using Missions.Battles;
using Missions.Messages;
using Moq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Regression coverage for replicated death presentation and kill-feed attribution.</summary>
public class BattleDeathMirrorTests : MissionTestEnvironment
{
    private const int OwnerDamage = 87;
    private const int PuppetHealth = 100;

    public BattleDeathMirrorTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false, 321, true, OwnerDamage, OwnerDamage, BoneBodyPartType.Head)]
    [InlineData(true, 321, true, OwnerDamage, OwnerDamage, BoneBodyPartType.Chest)]
    [InlineData(false, -1, false, OwnerDamage, PuppetHealth, BoneBodyPartType.Chest)]
    [InlineData(false, null, false, 0, PuppetHealth, BoneBodyPartType.Head)]
    public void OwnedDeath_ReplaysNativeBlowAndPreservesKillFeedContext(
        bool rejectUntilNextTick,
        int? ownerDeathAction,
        bool expectedKillFeedContext,
        int expectedSentDamage,
        int expectedDisplayedDamage,
        BoneBodyPartType victimBodyPart)
    {
        using var fixture = new MissionEngineFixture();
        var owner = Clients.First();
        var peer = Clients.Skip(1).First();
        SetControllerId(owner, "owner");
        SetControllerId(peer, "peer");

        string missionInstanceId = Guid.NewGuid().ToString();
        var victimId = Guid.NewGuid();
        var affectorId = Guid.NewGuid();
        Agent ownerVictim = null!, ownerAffector = null!, peerVictim = null!, peerAffector = null!;
        CoopBattleController ownerController = null!, peerController = null!;
        MockMission peerMission = null!;
        KillingBlow displayedBlow = default;
        Agent displayedAffector = null!;
        int replayedBlows = 0;

        BattleSpawnGate.BeginBattle(missionInstanceId);
        try
        {
            peer.Call(() =>
            {
                peerMission = CreateConnectedMission(fixture, peer, missionInstanceId);
                peerMission.Shell.DisableDying = rejectUntilNextTick;
                peerController = peer.Resolve<CoopBattleController>();
                var registry = peer.Resolve<INetworkAgentRegistry>();
                BasicCharacterObject character = Game.Current.PlayerTroop;
                peerVictim = peerMission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
                peerVictim.Health = PuppetHealth;
                peerAffector = peerMission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
                Assert.True(registry.TryRegisterAgent("owner", victimId, peerVictim));
                Assert.True(registry.TryRegisterAgent("peer", affectorId, peerAffector));
                peerMission.RegisteredBlow = (_, _) => replayedBlows++;
                var killFeed = new Mock<MissionBehavior>();
                killFeed.Setup(behavior => behavior.OnAgentRemoved(
                        peerVictim, It.IsAny<Agent>(), AgentState.Killed, It.IsAny<KillingBlow>()))
                    .Callback((Agent victim, Agent affector, AgentState _, KillingBlow killingBlow) =>
                    {
                        ReplicatedDeathKillFeedPatch.Prefix(victim, ref affector, ref killingBlow);
                        displayedAffector = affector;
                        displayedBlow = killingBlow;
                    });
                peerMission.Shell.MissionBehaviors.Add(killFeed.Object);
            });

            owner.Call(() =>
            {
                var mock = CreateConnectedMission(fixture, owner, missionInstanceId);
                ownerController = owner.Resolve<CoopBattleController>();
                var registry = owner.Resolve<INetworkAgentRegistry>();
                BasicCharacterObject character = Game.Current.PlayerTroop;
                ownerVictim = mock.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
                ownerAffector = mock.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent("owner", victimId, ownerVictim));
                Assert.True(registry.TryRegisterAgent("peer", affectorId, ownerAffector));

                var blow = new Blow(ownerAffector.Index)
                {
                    InflictedDamage = OwnerDamage,
                    DamageType = DamageTypes.Pierce,
                    VictimBodyPart = victimBodyPart,
                };
                var killingBlow = ownerDeathAction is int action
                    ? new KillingBlow(blow, Vec3.Zero, Vec3.Zero, action, 0)
                    : default;
                ownerController.OnAgentRemoved(ownerVictim, ownerAffector, AgentState.Killed, killingBlow);
            });

            var message = Assert.Single(peer.InternalMessages.GetMessages<NetworkBattleAgentDied>());
            Assert.Equal(victimId, message.AgentId);
            Assert.Equal(affectorId, message.AffectorAgentId);
            Assert.False(message.Wounded);
            Assert.Equal(expectedKillFeedContext, message.HasKillFeedContext);
            Assert.Equal(expectedSentDamage, message.InflictedDamage);
            Assert.Equal(victimBodyPart, message.VictimBodyPart);

            Assert.True(AgentMirror.TryGet(peerVictim, out var victimMirror));
            if (rejectUntilNextTick)
            {
                Assert.True(victimMirror.IsActive);
                Assert.Equal((float)PuppetHealth, victimMirror.Health);
                peer.Call(() =>
                {
                    Assert.True(peer.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(victimId, out _));
                    victimMirror.Mission.DisableDying = false;
                    peerController.OnMissionTick(0f);
                });
            }
            Assert.False(victimMirror.IsActive);
            Assert.True(victimMirror.WasKilled);
            Assert.Equal(1, replayedBlows);
            var replayedBlow = peerMission.LastRegisteredBlow;
            Assert.Equal(peerAffector.Index, replayedBlow.OwnerId);
            Assert.Equal(PuppetHealth, replayedBlow.InflictedDamage);
            Assert.Equal(message.VictimBodyPart, replayedBlow.VictimBodyPart);
            Assert.Same(peerAffector, displayedAffector);
            Assert.True(displayedBlow.IsValid);
            Assert.Equal(expectedDisplayedDamage, displayedBlow.InflictedDamage);
            Assert.Equal(victimBodyPart, displayedBlow.VictimBodyPart);

            peer.Call(() =>
            {
                var registry = peer.Resolve<INetworkAgentRegistry>();
                Assert.False(registry.TryGetAgentInfo(victimId, out _));
                Assert.True(registry.TryGetAgentInfo(affectorId, out var affectorInfo));
                Assert.Same(peerAffector, affectorInfo.Agent);
            });

            GC.KeepAlive(ownerController);
            GC.KeepAlive(peerController);
        }
        finally
        {
            BattleSpawnGate.EndBattle();
        }
    }

    [Fact]
    public void DeathWithMissingAffector_StillAppliesAndDeregistersThePuppet()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var victimId = Guid.NewGuid();
        Agent peerVictim = null!;
        CoopBattleController peerController = null!;

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            peerController = peer.Resolve<CoopBattleController>();
            var registry = peer.Resolve<INetworkAgentRegistry>();
            peerVictim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("owner", victimId, peerVictim));

            peer.Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleAgentDied(
                    victimId,
                    wounded: true,
                    Guid.NewGuid(),
                    inflictedDamage: 100,
                    victimBodyPart: BoneBodyPartType.Neck,
                    hasKillFeedContext: true));

            Assert.False(registry.TryGetAgentInfo(victimId, out _));
            Assert.Equal(-1, mock.LastRegisteredBlow.OwnerId);
        });

        Assert.True(AgentMirror.TryGet(peerVictim, out var victimMirror));
        Assert.False(victimMirror.IsActive);
        Assert.False(victimMirror.WasKilled);

        GC.KeepAlive(peerController);
    }

    [Fact]
    public void DeathWithMountAffector_AppliesWithoutReplayingAMissingWeaponSlot()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var victimId = Guid.NewGuid();
        var affectorId = Guid.NewGuid();
        Agent peerVictim = null!;
        Agent peerMount = null!;
        CoopBattleController peerController = null!;

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            peerController = peer.Resolve<CoopBattleController>();
            var registry = peer.Resolve<INetworkAgentRegistry>();
            peerVictim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            peerMount = mock.SpawnMount();
            Assert.True(registry.TryRegisterAgent("owner", victimId, peerVictim));
            Assert.True(registry.TryRegisterAgent("owner", affectorId, peerMount));

            peer.Resolve<IMessageBroker>().Publish(this,
                new NetworkBattleAgentDied(
                    victimId,
                    wounded: true,
                    affectorId,
                    inflictedDamage: 100,
                    victimBodyPart: BoneBodyPartType.Chest,
                    hasKillFeedContext: true));

            Assert.False(registry.TryGetAgentInfo(victimId, out _));
            Assert.True(registry.TryGetAgentInfo(affectorId, out var affectorInfo));
            Assert.Same(peerMount, affectorInfo.Agent);
            Assert.Equal(peerMount.Index, mock.LastRegisteredBlow.OwnerId);
        });

        Assert.True(AgentMirror.TryGet(peerVictim, out var victimMirror));
        Assert.False(victimMirror.IsActive);
        Assert.False(victimMirror.WasKilled);

        GC.KeepAlive(peerController);
    }

    [Theory]
    [InlineData(true, Agent.MortalityState.Mortal, MissionMode.Battle, false, 100f)]
    [InlineData(true, Agent.MortalityState.Mortal, MissionMode.Battle, true, 100f)]
    [InlineData(false, Agent.MortalityState.Immortal, MissionMode.Battle, false, 100f)]
    [InlineData(false, Agent.MortalityState.Mortal, MissionMode.Conversation, true, 100f)]
    [InlineData(false, Agent.MortalityState.Mortal, MissionMode.CutScene, false, 100f)]
    [InlineData(true, Agent.MortalityState.Mortal, MissionMode.Battle, true, 1f)]
    public void RejectedDeath_RetainsPuppetAndAttributionUntilRetrySucceeds(
        bool disableDying, Agent.MortalityState mortality, MissionMode mode, bool wounded, float health)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            var casualties = new CasualtyAttributionMap();
            var mountRepairer = new Mock<IPuppetMountStateRepairer>();
            using var applier = new PuppetDeathApplier(
                broker, peer.Resolve<ICoopMissionComponent>(), casualties, mountRepairer.Object);
            var victimId = Guid.NewGuid();
            var victim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(AgentMirror.TryGet(victim, out var mirror));
            Assert.True(registry.TryRegisterAgent("owner", victimId, victim));
            casualties.Record(victimId, "party", 7, "troop");
            mirror.Health = health;
            mock.Shell.DisableDying = disableDying;
            mock.Shell._missionMode = mode;
            victim.SetMortalityState(mortality);
            var death = new NetworkBattleAgentDied(
                victimId, wounded, Guid.Empty, 100, BoneBodyPartType.Head, hasKillFeedContext: true);

            int registeredBlows = 0;
            mock.RegisteredBlow = (_, _) => registeredBlows++;
            broker.Publish(this, death);
            applier.DrainPendingDeaths();
            applier.DrainPendingDeaths();
            applier.DrainPendingDeaths();

            Assert.Equal(0, registeredBlows);
            Assert.True(mirror.IsActive);
            Assert.Equal(health, mirror.Health);
            Assert.True(registry.TryGetAgentInfo(victimId, out var info));
            Assert.Same(victim, info.Agent);
            Assert.Equal("party", casualties.GetOrDefault(victimId).MapEventPartyId);
            mountRepairer.Verify(x => x.RepairAfterRiderDeath(It.IsAny<Agent>()), Times.Never);

            mock.Shell.DisableDying = false;
            mock.Shell._missionMode = MissionMode.Battle;
            victim.SetMortalityState(Agent.MortalityState.Mortal);
            applier.DrainPendingDeaths();

            Assert.False(mirror.IsActive);
            Assert.Equal(!wounded, mirror.WasKilled);
            Assert.False(registry.TryGetAgentInfo(victimId, out _));
            Assert.Null(casualties.GetOrDefault(victimId).MapEventPartyId);

            Assert.Equal(1, registeredBlows);
            broker.Publish(this, death);
            applier.DrainPendingDeaths();
            applier.DrainPendingDeaths();
            Assert.Equal(1, registeredBlows);
            mountRepairer.Verify(x => x.RepairAfterRiderDeath(It.IsAny<Agent>()), Times.Once);
        });
    }

    [Theory]
    [InlineData(false, 0f, false)]
    [InlineData(true, 0f, true)]
    [InlineData(false, 0.5f, true)]
    [InlineData(true, 0.999f, true)]
    public void ActiveBelowOneHealthPuppet_ReceivesTerminalBlowBeforeDeregistration(
        bool wounded, float health, bool guardsEnabled)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetDeathApplier(
                broker, peer.Resolve<ICoopMissionComponent>(), new CasualtyAttributionMap(),
                peer.Resolve<IPuppetMountStateRepairer>());
            var victimId = Guid.NewGuid();
            var victim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(AgentMirror.TryGet(victim, out var mirror));
            mirror.Health = health;
            mock.Shell.DisableDying = guardsEnabled;
            mock.Shell._missionMode = guardsEnabled ? MissionMode.Conversation : MissionMode.Battle;
            victim.SetMortalityState(guardsEnabled ? Agent.MortalityState.Immortal : Agent.MortalityState.Mortal);
            Assert.True(registry.TryRegisterAgent("owner", victimId, victim));

            broker.Publish(this, new NetworkBattleAgentDied(
                victimId, wounded, Guid.Empty, 0, default, hasKillFeedContext: false));

            Assert.False(mirror.IsActive);
            Assert.Equal(!wounded, mirror.WasKilled);
            Assert.Equal(1, mock.LastRegisteredBlow.InflictedDamage);
            Assert.False(registry.TryGetAgentInfo(victimId, out _));
        });
    }

    [Fact]
    public void DeathBeforeRegistration_AppliesWhenPendingDeathsDrain()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var victimId = Guid.NewGuid();
        Agent peerVictim = null!;

        peer.Call(() =>
        {
            var mock = fixture.CreateMission(peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var broker = peer.Resolve<IMessageBroker>();
            using var applier = new PuppetDeathApplier(
                broker,
                peer.Resolve<ICoopMissionComponent>(),
                new CasualtyAttributionMap(),
                peer.Resolve<IPuppetMountStateRepairer>());

            broker.Publish(this,
                new NetworkBattleAgentDied(
                    victimId,
                    wounded: false,
                    Guid.Empty,
                    inflictedDamage: 100,
                    victimBodyPart: BoneBodyPartType.Head,
                    hasKillFeedContext: true));

            applier.DrainPendingDeaths();

            peerVictim = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("owner", victimId, peerVictim));

            applier.DrainPendingDeaths();
            Assert.False(registry.TryGetAgentInfo(victimId, out _));
        });

        Assert.True(AgentMirror.TryGet(peerVictim, out var victimMirror));
        Assert.False(victimMirror.IsActive);
        Assert.True(victimMirror.WasKilled);
    }

    // CR-RUT8F: a crash came after deaths that waited for their puppet to spawn. Each applied death logs one
    // line before RegisterBlow, drained ones too, with the puppet's age since it was registered.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AppliedDeath_LogsOneApplyingLine_WithDrainedAndSpawnAge(bool drained)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var victimId = Guid.NewGuid();
        var lines = new ConcurrentQueue<string>();
        Action<string> capture = message =>
        {
            if (message.Contains("[DeathDiag] Applying death") && message.Contains(victimId.ToString()))
                lines.Enqueue(message);
        };
        OutputSinkManager.AddLogCallback(capture);

        try
        {
            peer.Call(() =>
            {
                var mock = fixture.CreateMission(peer);
                var registry = peer.Resolve<INetworkAgentRegistry>();
                var broker = peer.Resolve<IMessageBroker>();
                using var applier = new PuppetDeathApplier(
                    broker,
                    peer.Resolve<ICoopMissionComponent>(),
                    new CasualtyAttributionMap(),
                    peer.Resolve<IPuppetMountStateRepairer>());
                var death = new NetworkBattleAgentDied(
                    victimId,
                    wounded: false,
                    Guid.Empty,
                    inflictedDamage: 100,
                    victimBodyPart: BoneBodyPartType.Head,
                    hasKillFeedContext: true);

                if (drained) broker.Publish(this, death);

                var victim = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent("owner", victimId, victim));

                if (drained) applier.DrainPendingDeaths();
                else broker.Publish(this, death);

                Assert.False(registry.TryGetAgentInfo(victimId, out _));
            });
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(capture);
        }

        string line = Assert.Single(lines);
        Assert.Contains($"drained={drained}", line);
        Assert.Contains("spawnAgeSec=0.000", line);
        Assert.Contains("riderIndex=-1", line);
        Assert.Contains("mountIndex=-1", line);
    }
}
