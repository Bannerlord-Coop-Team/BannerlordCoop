using System.Reflection;
using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using Missions;
using Missions.Agents.Patches;
using Missions.Messages;
using Missions.Tournaments;
using Missions.Tournaments.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Tournaments;

/// <summary>Checks tournament knockouts: their ordering behind the causing blow and the horse a rider leaves.</summary>
public class TournamentKnockoutTests : MissionTestEnvironment
{
    public TournamentKnockoutTests(ITestOutputHelper output) : base(output) { }

    public static IEnumerable<object[]> RiderHealthCases()
    {
        static object[] Hit(
            string origin, string receiver, float originHealth, float receiverHealth, bool knockout, bool removeAttacker)
            => new object[] { origin, receiver, originHealth, receiverHealth, knockout, removeAttacker };

        yield return Hit("fighter", "host", 40f, 100f, knockout: true, removeAttacker: false);
        yield return Hit("host", "observer", 100f, 40f, knockout: false, removeAttacker: false);
        yield return Hit("fighter", "host", 40f, 100f, knockout: true, removeAttacker: true);
    }

    [Theory]
    [MemberData(nameof(RiderHealthCases))]
    public void DifferentRiderHealth_ReceiverReplaysTheAttackersKnockoutDecision(
        string originId, string receiverId, float originHealth, float receiverHealth, bool knockout, bool removeAttacker)
    {
        using var fixture = new MissionEngineFixture();
        var clients = Clients.ToArray();
        var receiver = clients[0];
        var origin = clients[1];
        SetControllerId(receiver, receiverId);
        SetControllerId(origin, originId);
        var scheduler = origin.Resolve<IVirtualNetworkScheduler>();
        scheduler.DefaultLatency = TimeSpan.FromMilliseconds(150);
        Guid attackerId = Guid.NewGuid();
        Guid riderId = Guid.NewGuid();
        Guid mountId = Guid.NewGuid();
        var manifest = CreateManifest(attackerId, riderId, mountId,
            attackerControllerId: originId, victimControllerId: "host");
        var snapshot = CreateLiveMatchSnapshot(originId);
        CoopTournamentController originController = null;
        Agent remoteRider = null;
        foreach (var client in new[] { receiver, origin })
        {
            client.Call(() =>
            {
                var mock = CreateConnectedMission(fixture, client, "mission");
                var controller = client.Resolve<CoopTournamentController>();
                Configure(controller, manifest, snapshot);
                StageRuntimeStatePublisher(mock, controller);
                var registry = client.Resolve<INetworkAgentRegistry>();
                var attacker = mock.SpawnAgent(
                    new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent(originId, attackerId, attacker));
                var (rider, _) = SpawnMountedFighter(mock, registry, "host", riderId, mountId);
                rider.Health = client == receiver ? receiverHealth : originHealth;
                if (client == receiver) remoteRider = rider;
                else originController = controller;
            });
        }

        origin.Call(() =>
        {
            var registry = origin.Resolve<INetworkAgentRegistry>();
            Assert.True(registry.TryGetAgentInfo(attackerId, out var attacker));
            Assert.True(registry.TryGetAgentInfo(riderId, out var victim));
            Agent rider = victim.Agent;
            var blow = new Blow(attacker.Agent.Index) { InflictedDamage = 60, DamageType = DamageTypes.Cut };
            var collision = new AttackCollisionData { _collisionResult = (int)CombatCollisionResult.StrikeAgent };
            Assert.False(originController.InterceptBlow(rider, blow, collision));
            Invoke(originController, "ProcessPendingLocalDamage", false);
            Assert.Equal(!knockout, rider.IsActive());
            Assert.Equal(knockout ? 0f : 40f, rider.Health);
        });

        if (removeAttacker)
            receiver.Call(() => Assert.True(receiver.Resolve<INetworkAgentRegistry>().RemoveAgent(attackerId)));
        scheduler.AdvanceBy(scheduler.DefaultLatency);

        receiver.Call(() =>
        {
            var hit = Assert.Single(receiver.InternalMessages.GetMessages<NetworkApplyTournamentDamage>());
            Assert.Equal(knockout, hit.IsKnockout);
            Assert.Equal(!knockout, remoteRider.IsActive());
            Assert.Equal(knockout ? 0f : 1f, remoteRider.Health);
            var registry = receiver.Resolve<INetworkAgentRegistry>();
            Assert.Equal(!knockout, registry.TryGetAgentInfo(riderId, out _));
            Assert.True(registry.TryGetAgentInfo(mountId, out var horse));
            Assert.True(horse.Agent.IsActive());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HostChangeOvertakesNpcKnockout_NewHostReplaysTheHitAndCorrectsTheRoster(bool hasAttacker)
    {
        using var fixture = new MissionEngineFixture();
        var successor = Clients.First();
        SetControllerId(successor, "successor");

        successor.Call(() =>
        {
            Guid attackerId = Guid.NewGuid();
            Guid riderId = Guid.NewGuid();
            Guid mountId = Guid.NewGuid();
            var (attacker, rider, _) = StageHostChange(fixture, successor, attackerId, riderId, mountId);
            var registry = successor.Resolve<INetworkAgentRegistry>();
            var broker = successor.Resolve<IMessageBroker>();
            var sent = successor.Resolve<MockBattleNetwork>().NetworkSentMessages;
            var initial = Assert.Single(sent.GetMessages<NetworkTournamentRuntimeState>());
            Assert.Single(initial.Agents, agent => agent.AgentId == riderId);
            sent.Clear();

            // The old host's mission messages stay in order, but arrive after the campaign update.
            broker.Publish(this, CreateDamage("host", 1, riderId,
                hasAttacker ? attackerId : Guid.Empty, hasAttacker ? attacker.Index : -1, 60, isKnockout: true));
            broker.Publish(this, new NetworkTournamentAgentKnockedOut(
                "session", "match", 1, "host", 1, riderId, "host", 1));

            Assert.False(rider.IsActive());
            Assert.False(registry.TryGetAgentInfo(riderId, out _));
            var knockout = Assert.Single(sent.GetMessages<NetworkTournamentAgentKnockedOut>());
            Assert.Equal("successor", knockout.OriginControllerId);
            Assert.Equal("host", knockout.DamageOriginControllerId);
            var corrected = Assert.Single(sent.GetMessages<NetworkTournamentRuntimeState>());
            Assert.DoesNotContain(corrected.Agents, agent => agent.AgentId == riderId);
            Assert.Single(corrected.Agents, agent => agent.AgentId == mountId);
        });
    }

    [Fact]
    public void NewHostKnocksOutFighterAfterHostChange_ObserverAppliesIt()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");

        observer.Call(() =>
        {
            Guid attackerId = Guid.NewGuid();
            Guid riderId = Guid.NewGuid();
            Guid mountId = Guid.NewGuid();
            var (attacker, rider, revision) = StageHostChange(fixture, observer, attackerId, riderId, mountId);
            var broker = observer.Resolve<IMessageBroker>();
            var registry = observer.Resolve<INetworkAgentRegistry>();
            Assert.True(rider.IsActive());

            broker.Publish(this, CreateDamage("successor", 1, riderId, attackerId, attacker.Index, 100,
                isKnockout: true, revision: revision));

            // The knockout notice alone can fade the rider, so check the blow first.
            Assert.False(rider.IsActive());
            broker.Publish(this, new NetworkTournamentAgentKnockedOut(
                "session", "match", revision, "successor", 1, riderId, "successor", 1));
            Assert.False(registry.TryGetAgentInfo(riderId, out _));
            Assert.True(registry.TryGetAgentInfo(mountId, out var mount));
            Assert.True(mount.Agent.IsActive());
        });
    }

    [Fact]
    public void RuntimeStateWithoutRider_KeepsLivingMountOnObserver()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");
        observer.Call(() =>
        {
            var mock = fixture.CreateMission(observer);
            var controller = observer.Resolve<CoopTournamentController>();
            Guid riderId = Guid.NewGuid();
            Guid mountId = Guid.NewGuid();
            Configure(controller, CreateManifest(Guid.NewGuid(), riderId, mountId));
            var registry = observer.Resolve<INetworkAgentRegistry>();
            var (rider, _) = SpawnMountedFighter(mock, registry, "victim", riderId, mountId);

            var horse = new TournamentAgentRuntimeData(
                mountId, 75, Array.Empty<TournamentMissionWeaponData>(), currentEquipment: null);
            var state = new NetworkTournamentRuntimeState(
                "session", "match", 1, "host", 1, Array.Empty<TournamentTeamScoreData>(),
                new[] { horse }, Array.Empty<TournamentWorldItemRuntimeData>());
            observer.Resolve<IMessageBroker>().Publish(this, state);

            Assert.False(registry.TryGetAgentInfo(riderId, out _));
            Assert.False(rider.IsActive());
            Assert.True(registry.TryGetAgentInfo(mountId, out var info));
            Assert.True(info.Agent.IsActive(), "Runtime reconciliation faded the living horse");
            Assert.Null(info.Agent.RiderAgent);
            Assert.Equal(75f, info.Agent.Health);
        });
    }

    [Fact]
    public void RiderOwnerLeavingBeforeItsKnockoutArrives_KeepsRuntimeStateFlowing()
    {
        using var fixture = new MissionEngineFixture();
        var observer = Clients.First();
        SetControllerId(observer, "observer");
        observer.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, observer, "mission");
            Guid attackerId = Guid.NewGuid();
            Guid riderId = Guid.NewGuid();
            Guid mountId = Guid.NewGuid();
            Configure(observer.Resolve<CoopTournamentController>(), CreateManifest(attackerId, riderId, mountId));
            var registry = observer.Resolve<INetworkAgentRegistry>();
            Agent attacker = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(registry.TryRegisterAgent("host", attackerId, attacker));
            SpawnMountedFighter(mock, registry, "victim", riderId, mountId);
            var broker = observer.Resolve<IMessageBroker>();
            // The host still lists the knocked out rider's horse, but the departure took it here first.
            broker.Publish(this, new MissionPeerDisconnected("victim", "mission"));
            Assert.False(registry.TryGetAgentInfo(mountId, out _));

            var empty = Array.Empty<TournamentMissionWeaponData>();
            var agents = new[]
            {
                new TournamentAgentRuntimeData(attackerId, 40, empty, currentEquipment: null),
                new TournamentAgentRuntimeData(mountId, 75, empty, currentEquipment: null)
            };
            broker.Publish(this, new NetworkTournamentRuntimeState(
                "session", "match", 1, "host", 1, Array.Empty<TournamentTeamScoreData>(),
                agents, Array.Empty<TournamentWorldItemRuntimeData>()));

            Assert.Equal(40f, attacker.Health);
        });
    }

    [Fact]
    public void RiderKnockout_KeepsLivingMountAndRepairsHostPuppetHorse()
    {
        using var fixture = new MissionEngineFixture();
        var clients = Clients.ToArray();
        var host = clients[0];
        var owner = clients[1];
        SetControllerId(host, "host");
        SetControllerId(owner, "victim");

        Guid riderId = Guid.NewGuid();
        Guid mountId = Guid.NewGuid();
        var manifest = CreateManifest(Guid.NewGuid(), riderId, mountId);
        var controllers = new Dictionary<EnvironmentInstance, CoopTournamentController>();
        foreach (var client in new[] { host, owner })
        {
            client.Call(() =>
            {
                var mock = CreateConnectedMission(fixture, client, "mission");
                var controller = client.Resolve<CoopTournamentController>();
                Configure(controller, manifest);
                controllers[client] = controller;
                SpawnMountedFighter(mock, client.Resolve<INetworkAgentRegistry>(), "victim", riderId, mountId);
            });
        }

        owner.Call(() =>
        {
            Assert.True(owner.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(riderId, out var riderInfo));
            controllers[owner].OnAgentRemoved(riderInfo.Agent, null, AgentState.Unconscious, default);
        });

        foreach (var client in new[] { host, owner })
        {
            client.Call(() =>
            {
                var registry = client.Resolve<INetworkAgentRegistry>();
                Assert.False(registry.TryGetAgentInfo(riderId, out _));
                Assert.True(registry.TryGetAgentInfo(mountId, out var mountInfo), "Living horse was unregistered");
                Assert.True(mountInfo.Agent.IsActive(), "Living horse was faded out");
            });
        }

        host.Call(() =>
        {
            Assert.True(host.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(mountId, out var mountInfo));
            Assert.Equal(AgentControllerType.None, mountInfo.Agent.Controller);
            Assert.True(AgentMirror.TryGet(mountInfo.Agent, out var mountMirror));
            Assert.Single(mountMirror.Components.OfType<CommonAIComponent>());
        });
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(10, true)]
    public void ReplayedBlowThatUnseatsRider_KeepsRiderlessPuppetHorseAi(int damage, bool riderSurvives)
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        SetControllerId(host, "host");

        host.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, host, "mission");
            var (victim, mount, mountId, blow) = StageBlowOnMountedRider(host, mock, damage);
            // A lethal blow already unseats the rider in the mock, so the flag unseats only the rider who survives.
            mock.DismountRiderOnNextBlow = riderSurvives;

            host.Resolve<IMessageBroker>().Publish(this, blow);

            Assert.Equal(riderSurvives, victim.IsActive());
            Assert.Null(victim.MountAgent);
            Assert.True(host.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(mountId, out _));
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            Assert.True(mountMirror.IsActive);
            Assert.Null(mountMirror.RiderAgent);
            Assert.Equal(AgentControllerType.None, mountMirror.Controller);
            Assert.Single(mountMirror.Components.OfType<CommonAIComponent>());
        });
    }

    [Fact]
    public void LethalReplayedBlowOnMountedRider_ReleasesTheRidersHorseReservation()
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        SetControllerId(host, "host");

        host.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, host, "mission");
            var (victim, mount, _, blow) = StageBlowOnMountedRider(host, mock, 100);
            mount.AddComponent(new CommonAIComponent(mount));
            mount.CommonAIComponent.OnMountReserved(victim.Index);

            host.Resolve<IMessageBroker>().Publish(this, blow);

            Assert.False(victim.IsActive());
            Assert.Equal(-1, mount.CommonAIComponent.ReservedRiderAgentIndex);
        });
    }

    [Fact]
    public void HostRuntimeStateAfterMountedRiderKnockout_UpdatesObserverHorseHealthAndTeamScore()
    {
        using var fixture = new MissionEngineFixture();
        var clients = Clients.ToArray();
        var host = clients[0];
        var observer = clients[1];
        SetControllerId(host, "host");
        SetControllerId(observer, "observer");

        const string peer = "peer";
        Guid attackerId = Guid.NewGuid();
        Guid riderId = Guid.NewGuid();
        Guid mountId = Guid.NewGuid();
        // The peer's fighter knocks out an NPC rider the host drives.
        var manifest = CreateManifest(
            attackerId, riderId, mountId, attackerControllerId: peer, victimControllerId: "host");
        TournamentSessionSnapshot snapshot = CreateLiveMatchSnapshot(peer);
        Assert.True(
            TournamentSpawnManifestValidator.IsValid(manifest, snapshot, out string rejectionReason), rejectionReason);
        var behaviors = new Dictionary<EnvironmentInstance, CoopTournamentBehavior>();
        foreach (var client in new[] { host, observer })
        {
            client.Call(() =>
            {
                var mock = CreateConnectedMission(fixture, client, "mission");
                var controller = client.Resolve<CoopTournamentController>();
                behaviors[client] = Configure(controller, manifest, snapshot);
                if (client == host) StageRuntimeStatePublisher(mock, controller);
                var registry = client.Resolve<INetworkAgentRegistry>();
                Agent attacker = mock.SpawnAgent(
                    new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent(peer, attackerId, attacker));
                SpawnMountedFighter(mock, registry, "host", riderId, mountId);
            });
        }

        var runtimeStates = new List<NetworkTournamentRuntimeState>();
        observer.Resolve<IMessageBroker>().Subscribe<NetworkTournamentRuntimeState>(
            payload => runtimeStates.Add(payload.What));
        // The observer's horse starts off the host's health, so the equal below fails unless the host's row is applied.
        const float observerMountHealth = 60f;
        observer.Call(() =>
        {
            Assert.True(observer.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(mountId, out var mountInfo));
            mountInfo.Agent.Health = observerMountHealth;
        });
        float hostMountHealth = 0f;
        int hostAttackerTeamScore = 0;

        host.Call(() =>
        {
            var registry = host.Resolve<INetworkAgentRegistry>();
            Assert.True(registry.TryGetAgentInfo(attackerId, out var attackerInfo));
            // A score the observer lacks makes the same packet apply team scores after the horse's health.
            var attackerTeam = behaviors[host].CurrentMatch.Teams.First();
            attackerTeam.Participants.First().AddScore(3);
            host.Resolve<IMessageBroker>().Publish(
                this,
                CreateDamage(peer, 1, riderId, attackerId, attackerInfo.Agent.Index, 100, isKnockout: true));
            Assert.False(registry.TryGetAgentInfo(riderId, out _), "The host kept its knocked out rider registered");
            Assert.True(registry.TryGetAgentInfo(mountId, out var mountInfo));
            hostMountHealth = mountInfo.Agent.Health;
            Assert.NotEqual(observerMountHealth, hostMountHealth);
            hostAttackerTeamScore = attackerTeam.Score;
        });

        observer.Call(() =>
        {
            NetworkTournamentRuntimeState runtimeState = Assert.Single(runtimeStates);
            Assert.Single(runtimeState.Agents, agent => agent.AgentId == mountId);
            Assert.DoesNotContain(runtimeState.Agents, agent => agent.AgentId == riderId);
            Assert.True(
                observer.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(mountId, out var mountInfo),
                "Runtime state dropped the horse");
            Assert.Equal(hostMountHealth, mountInfo.Agent.Health);
            Assert.Equal(hostAttackerTeamScore, behaviors[observer].CurrentMatch.Teams.First().Score);
        });
    }

    [Fact]
    public void VictimKnockoutArrivingFirst_IsDeferredUntilHostAppliesCausingDamage()
    {
        using var fixture = new MissionEngineFixture();
        var clients = Clients.ToArray();
        var host = clients[0];
        var victimOwner = clients[1];
        SetControllerId(host, "host");
        SetControllerId(victimOwner, "victim");

        Guid attackerId = Guid.NewGuid();
        Guid victimId = Guid.NewGuid();
        TournamentSpawnManifestData manifest = CreateManifest(attackerId, victimId);
        CoopTournamentController hostController = null;
        Agent hostVictim = null;

        host.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, host, "mission");
            hostController = host.Resolve<CoopTournamentController>();
            Configure(hostController, manifest);
            var registry = host.Resolve<INetworkAgentRegistry>();
            Agent attacker = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.AI));
            hostVictim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));

            Assert.True(registry.TryRegisterAgent("host", attackerId, attacker));
            Assert.True(registry.TryRegisterAgent("victim", victimId, hostVictim));
        });

        victimOwner.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, victimOwner, "mission");
            var controller = victimOwner.Resolve<CoopTournamentController>();
            Configure(controller, manifest);
            var registry = victimOwner.Resolve<INetworkAgentRegistry>();
            Agent attacker = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Agent victim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));

            Assert.True(registry.TryRegisterAgent("host", attackerId, attacker));
            Assert.True(registry.TryRegisterAgent("victim", victimId, victim));

            var causingDamage = CreateDamage("host", 7, victimId, attackerId, attacker.Index, 100, isKnockout: true);
            SetField(controller, "activeDamageMessage", causingDamage);

            controller.OnAgentRemoved(victim, attacker, AgentState.Killed, default);
        });

        host.Call(() =>
        {
            var registry = host.Resolve<INetworkAgentRegistry>();
            Assert.True(hostController.Session.IsLocalHost);
            Assert.True(registry.TryGetAgentInfo(victimId, out _));
            Assert.True(AgentMirror.TryGet(hostVictim, out var victimMirror));
            Assert.True(victimMirror.IsActive);
            Assert.Equal(100f, victimMirror.Health);
            NetworkTournamentAgentKnockedOut pending = Assert.Single(
                GetField<List<NetworkTournamentAgentKnockedOut>>(hostController, "pendingKnockouts"));
            Assert.Equal("host", pending.DamageOriginControllerId);
            Assert.Equal(7, pending.DamageSequence);

            Assert.True(registry.TryGetAgentInfo(attackerId, out var attackerInfo));
            var causingDamage = CreateDamage("host", 7, victimId, attackerId, attackerInfo.Agent.Index, 100, isKnockout: true);
            Invoke(hostController, "ApplyTournamentDamage", causingDamage);

            Assert.True(GetField<TournamentMessageSequenceLedger>(
                hostController, "appliedDamageSequences").HasReached("host", 7));
            Assert.Equal(0f, victimMirror.Health);
            Assert.False(victimMirror.IsActive);
            Assert.False(registry.TryGetAgentInfo(victimId, out _));
        });
    }

    private (Agent Attacker, Agent Rider, long Revision) StageHostChange(
        MissionEngineFixture fixture, EnvironmentInstance client, Guid attackerId, Guid riderId, Guid mountId)
    {
        var mock = CreateConnectedMission(fixture, client, "mission");
        mock.Shell._listeners = new List<IMissionListener>();
        var controller = client.Resolve<CoopTournamentController>();
        controller.Mission = mock.Shell;
        var manifest = CreateManifest(attackerId, riderId, mountId, victimControllerId: "host");
        var snapshot = CreateLiveMatchSnapshot(null, "host", "successor", "observer");
        var behavior = Configure(controller, manifest, snapshot);
        SetField(behavior, "snapshot", snapshot);
        var fight = ObjectHelper.SkipConstructor<CoopTournamentFightMissionController>();
        SetField(controller, "fightController", fight);
        StageRuntimeStatePublisher(mock, controller);
        var registry = client.Resolve<INetworkAgentRegistry>();
        var attacker = mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
        Assert.True(registry.TryRegisterAgent("host", attackerId, attacker));
        var (rider, _) = SpawnMountedFighter(mock, registry, "host", riderId, mountId);

        var sessions = new TournamentSessionRegistry();
        Assert.True(sessions.ApplySnapshot(snapshot));
        Assert.Equal(TournamentMutationStatus.Applied, sessions.TryStoreSpawnManifest(manifest, "host", out _));
        Assert.Equal(TournamentMutationStatus.Applied,
            sessions.TryLeaveActive("session", 1, "host", 0, null, out var migrated, out _));
        var broker = client.Resolve<IMessageBroker>();
        broker.Publish(this, new TournamentSessionUpdated(migrated));
        Assert.True(registry.TryGetAgentInfo(attackerId, out var attackerInfo));
        Assert.Equal("successor", attackerInfo.CurrentAuthority);
        return (attacker, rider, migrated.Revision);
    }

    private static CoopTournamentBehavior Configure(
        CoopTournamentController controller,
        TournamentSpawnManifestData manifest,
        TournamentSessionSnapshot snapshot = null)
    {
        Assert.True(controller.Session.TryApplyState(
            "session", "mission", 1, 1, "match", "host", Array.Empty<string>()));
        SetField(controller, "snapshot", snapshot ?? CreateSnapshot());
        SetField(controller, "latestManifest", manifest);
        if (snapshot == null) return null;

        // Like the controller's Initialize, a live bracket comes with its native tournament behavior.
        BannerManager.Initialize();
        CharacterObject character = (CharacterObject)Game.Current.PlayerTroop;
        var objects = new Mock<IObjectManager>();
        objects.Setup(manager => manager.TryGetObject("character", out character)).Returns(true);
        var behavior = ObjectHelper.SkipConstructor<CoopTournamentBehavior>();
        new TournamentNativeBracketHydrator(objects.Object).Apply(behavior, snapshot);
        SetField(controller, "tournamentBehavior", behavior);
        return behavior;
    }

    private static (Agent Rider, Agent Mount) SpawnMountedFighter(
        MockMission mock,
        INetworkAgentRegistry registry,
        string ownerId,
        Guid riderId,
        Guid mountId)
    {
        Agent rider = mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
        Agent mount = mock.SpawnMount(rider);
        Assert.True(registry.TryRegisterAgent(ownerId, riderId, rider));
        Assert.True(registry.TryRegisterAgent(ownerId, mountId, mount));
        return (rider, mount);
    }

    // PublishRuntimeState reads the mission's objects for dropped weapons.
    private static void StageRuntimeStatePublisher(MockMission mock, CoopTournamentController controller)
    {
        // The mock engine sends OnAgentRemoved only to behaviors in this list.
        mock.Shell.MissionBehaviors.Add(controller);
        SetField(mock.Shell, "_missionObjects", new MBList<MissionObject>());
    }

    private static (Agent Victim, Agent Mount, Guid MountId, NetworkApplyTournamentDamage Blow) StageBlowOnMountedRider(
        EnvironmentInstance host,
        MockMission mock,
        int damage)
    {
        const string peer = "peer";
        Guid attackerId = Guid.NewGuid();
        Guid victimId = Guid.NewGuid();
        Guid mountId = Guid.NewGuid();
        Configure(
            host.Resolve<CoopTournamentController>(),
            CreateManifest(attackerId, victimId, mountId, attackerControllerId: peer));
        var registry = host.Resolve<INetworkAgentRegistry>();
        Agent attacker = mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
        Assert.True(registry.TryRegisterAgent(peer, attackerId, attacker));
        var (victim, mount) = SpawnMountedFighter(mock, registry, "victim", victimId, mountId);
        var hit = CreateDamage(peer, 1, victimId, attackerId, attacker.Index, damage,
            isKnockout: CoopTournamentController.IsKnockoutBlow(victim.Health, damage));
        return (victim, mount, mountId, hit);
    }

    private static TournamentSpawnManifestData CreateManifest(
        Guid attackerId,
        Guid victimId,
        Guid mountId = default,
        string attackerControllerId = "host",
        string victimControllerId = "victim") =>
        new(
            "session",
            "match",
            1,
            1,
            1,
            new[]
            {
                CreateAgent(attackerId, "attacker", "attacker-team", attackerControllerId),
                CreateAgent(victimId, "victim", "victim-team", victimControllerId, mountId, seed: 2)
            });

    private static TournamentAgentSpawnData CreateAgent(
        Guid agentId,
        string slotId,
        string teamId,
        string controllerId,
        Guid mountId = default,
        int seed = 1) =>
        new(
            agentId,
            slotId,
            "character",
            seed,
            teamId,
            1,
            null,
            controllerId,
            Array.Empty<EquipmentElement>(),
            Vec3.Zero,
            new Vec2(0, 1),
            100,
            mountId,
            null,
            0,
            Array.Empty<EquipmentElement>(),
            mountId == Guid.Empty ? 0 : 100);

    private static NetworkApplyTournamentDamage CreateDamage(
        string originControllerId,
        long sequence,
        Guid victimId,
        Guid attackerId,
        int attackerIndex,
        int damage,
        bool isKnockout,
        long revision = 1) =>
        new(
            "session",
            "match",
            revision,
            originControllerId,
            sequence,
            victimId,
            attackerId,
            new Blow(attackerIndex)
            {
                InflictedDamage = damage,
                DamageType = attackerId == Guid.Empty ? DamageTypes.Blunt : DamageTypes.Cut,
                IsFallDamage = attackerId == Guid.Empty
            },
            default,
            isKnockout);

    private static TournamentSessionSnapshot CreateLiveMatchSnapshot(
        string? attackerControllerId, params string[] spectators)
    {
        var teams = new[]
        {
            new TournamentTeamData("attacker-team", new[] { "attacker" }, 0, false, 1, null),
            new TournamentTeamData("victim-team", new[] { "victim" }, 0, false, 1, null)
        };
        var match = new TournamentMatchData("match", "round", 1, 1, 1, teams, Array.Empty<string>());
        return CreateSnapshot(
            new[]
            {
                new TournamentContestantData(
                    "attacker", "character", 1, attackerControllerId, "Attacker",
                    attackerControllerId != null, false, false, null),
                new TournamentContestantData("victim", "character", 2, null, "Victim", false, false, false, null)
            },
            new[] { new TournamentRoundData("round", 0, 0, new[] { match }) }, spectators);
    }

    private static TournamentSessionSnapshot CreateSnapshot(
        TournamentContestantData[] contestants = null,
        TournamentRoundData[] rounds = null,
        params string[] spectators) =>
        new(
            "session",
            "mission",
            "town",
            "scene",
            null,
            TournamentSessionPhase.LiveMatch,
            1,
            1,
            "match",
            "host",
            spectators.Where(id => id != "host").ToArray(),
            contestants ?? Array.Empty<TournamentContestantData>(),
            spectators,
            Array.Empty<TournamentPlayerChoiceData>(),
            rounds ?? Array.Empty<TournamentRoundData>(),
            0,
            0,
            0,
            false,
            false,
            null);

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(target, value);
    }

    private static T GetField<T>(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        object value = field.GetValue(target);
        Assert.IsType<T>(value);
        return (T)value;
    }

    private static void Invoke(object target, string name, object argument)
    {
        MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(target, new[] { argument });
    }
}
