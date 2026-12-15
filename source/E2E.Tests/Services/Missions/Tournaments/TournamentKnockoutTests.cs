using System.Reflection;
using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments.Data;
using HarmonyLib;
using Missions;
using Missions.Agents.Patches;
using Missions.Tournaments;
using Missions.Tournaments.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Tournaments;

public class TournamentKnockoutTests : MissionTestEnvironment
{
    public TournamentKnockoutTests(ITestOutputHelper output) : base(output) { }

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
            Agent rider = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop));
            Agent mount = mock.SpawnMount(rider);
            Assert.True(registry.TryRegisterAgent("victim", riderId, rider));
            Assert.True(registry.TryRegisterAgent("victim", mountId, mount));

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
                var registry = client.Resolve<INetworkAgentRegistry>();
                Agent rider = mock.SpawnAgent(
                    new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
                Agent mount = mock.SpawnMount(rider);
                Assert.True(registry.TryRegisterAgent("victim", riderId, rider));
                Assert.True(registry.TryRegisterAgent("victim", mountId, mount));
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
    [InlineData(true)]
    [InlineData(false)]
    public void ReplayedBlowThatUnseatsRider_KeepsRiderlessPuppetHorseAi(bool lethal)
    {
        using var fixture = new MissionEngineFixture();
        var host = Clients.First();
        SetControllerId(host, "host");

        host.Call(() =>
        {
            var mock = CreateConnectedMission(fixture, host, "mission");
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
            Agent victim = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Agent mount = mock.SpawnMount(victim);
            Assert.True(registry.TryRegisterAgent(peer, attackerId, attacker));
            Assert.True(registry.TryRegisterAgent("victim", victimId, victim));
            Assert.True(registry.TryRegisterAgent("victim", mountId, mount));
            // A lethal blow already unseats the rider in the mock, so the flag unseats only the rider who survives.
            mock.DismountRiderOnNextBlow = !lethal;

            var damage = new NetworkApplyTournamentDamage(
                "session",
                "match",
                1,
                peer,
                1,
                victimId,
                attackerId,
                new Blow(attacker.Index) { InflictedDamage = lethal ? 100 : 10, DamageType = DamageTypes.Cut },
                default);
            host.Resolve<IMessageBroker>().Publish(this, damage);

            Assert.Equal(!lethal, victim.IsActive());
            Assert.Null(victim.MountAgent);
            Assert.True(registry.TryGetAgentInfo(mountId, out _));
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            Assert.True(mountMirror.IsActive);
            Assert.Null(mountMirror.RiderAgent);
            Assert.Equal(AgentControllerType.None, mountMirror.Controller);
            Assert.Single(mountMirror.Components.OfType<CommonAIComponent>());
        });
    }

    [Fact]
    public void HostRuntimeStateAfterLethalBlowOnMountedRider_KeepsHorseOnObserver()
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
        var manifest = CreateManifest(attackerId, riderId, mountId, attackerControllerId: peer);
        var controllers = new Dictionary<EnvironmentInstance, CoopTournamentController>();
        foreach (var client in new[] { host, observer })
        {
            client.Call(() =>
            {
                var mock = CreateConnectedMission(fixture, client, "mission");
                var controller = client.Resolve<CoopTournamentController>();
                Configure(controller, manifest);
                controllers[client] = controller;
                var registry = client.Resolve<INetworkAgentRegistry>();
                Agent attacker = mock.SpawnAgent(
                    new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
                Agent rider = mock.SpawnAgent(
                    new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
                Agent mount = mock.SpawnMount(rider);
                Assert.True(registry.TryRegisterAgent(peer, attackerId, attacker));
                Assert.True(registry.TryRegisterAgent("victim", riderId, rider));
                Assert.True(registry.TryRegisterAgent("victim", mountId, mount));
            });
        }

        host.Call(() =>
        {
            BannerManager.Initialize();
            var team = new TournamentTeamData("team", new[] { "attacker", "victim" }, 0, false, 1, null);
            var match = new TournamentMatchData(
                "match", "round", 1, 2, 1, new[] { team }, Array.Empty<string>());
            var liveSnapshot = new TournamentSessionSnapshot(
                "session", "mission", "town", "scene", null, TournamentSessionPhase.LiveMatch,
                1, 1, "match", "host", Array.Empty<string>(),
                new[]
                {
                    new TournamentContestantData(
                        "attacker", "character", 1, peer, "Attacker", true, false, false, null),
                    new TournamentContestantData(
                        "victim", "character", 2, "victim", "Victim", true, false, false, null)
                },
                Array.Empty<string>(), Array.Empty<TournamentPlayerChoiceData>(),
                new[] { new TournamentRoundData("round", 0, 0, new[] { match }) },
                0, 0, 0, false, false, null);
            CharacterObject character = (CharacterObject)Game.Current.PlayerTroop;
            var objects = new Mock<IObjectManager>();
            objects.Setup(manager => manager.TryGetObject("character", out character)).Returns(true);
            var behavior = ObjectHelper.SkipConstructor<CoopTournamentBehavior>();
            new TournamentNativeBracketHydrator(objects.Object).Apply(behavior, liveSnapshot);
            CoopTournamentController hostController = controllers[host];
            SetField(hostController, "snapshot", liveSnapshot);
            SetField(hostController, "tournamentBehavior", behavior);
            Mission.Current.MissionBehaviors.Add(hostController);
            // The arena has no dropped weapons; the runtime state reads this list for them.
            AccessTools.Field(typeof(Mission), "_missionObjects")
                .SetValue(Mission.Current, new MBList<MissionObject>());

            Assert.True(host.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(attackerId, out var attacker));
            var damage = new NetworkApplyTournamentDamage(
                "session",
                "match",
                1,
                peer,
                1,
                riderId,
                attackerId,
                new Blow(attacker.Agent.Index) { InflictedDamage = 100, DamageType = DamageTypes.Cut },
                default);
            host.Resolve<IMessageBroker>().Publish(this, damage);
        });

        observer.Call(() =>
        {
            var registry = observer.Resolve<INetworkAgentRegistry>();
            Assert.False(registry.TryGetAgentInfo(riderId, out _), "Runtime state kept the knocked out rider");
            Assert.True(registry.TryGetAgentInfo(mountId, out var mountInfo), "Runtime state dropped the horse");
            Assert.True(mountInfo.Agent.IsActive());
            Assert.Null(mountInfo.Agent.RiderAgent);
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

            var causingDamage = new NetworkApplyTournamentDamage(
                "session",
                "match",
                1,
                "host",
                7,
                victimId,
                attackerId,
                new Blow(attacker.Index) { InflictedDamage = 100, DamageType = DamageTypes.Cut },
                default);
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
            var causingDamage = new NetworkApplyTournamentDamage(
                "session",
                "match",
                1,
                "host",
                7,
                victimId,
                attackerId,
                new Blow(attackerInfo.Agent.Index)
                {
                    InflictedDamage = 100,
                    DamageType = DamageTypes.Cut
                },
                default);
            Invoke(hostController, "ApplyTournamentDamage", causingDamage);

            Assert.True(GetField<TournamentMessageSequenceLedger>(
                hostController, "appliedDamageSequences").HasReached("host", 7));
            Assert.Equal(0f, victimMirror.Health);
            Assert.False(victimMirror.IsActive);
            Assert.False(registry.TryGetAgentInfo(victimId, out _));
        });
    }

    private static void Configure(
        CoopTournamentController controller,
        TournamentSpawnManifestData manifest)
    {
        Assert.True(controller.Session.TryApplyState(
            "session", "mission", 1, 1, "match", "host", Array.Empty<string>()));
        SetField(controller, "snapshot", CreateSnapshot());
        SetField(controller, "latestManifest", manifest);
    }

    private static TournamentSpawnManifestData CreateManifest(
        Guid attackerId,
        Guid victimId,
        Guid mountId = default,
        string attackerControllerId = "host") =>
        new(
            "session",
            "match",
            1,
            1,
            1,
            new[]
            {
                CreateAgent(attackerId, "attacker", attackerControllerId),
                CreateAgent(victimId, "victim", "victim", mountId)
            });

    private static TournamentAgentSpawnData CreateAgent(
        Guid agentId,
        string slotId,
        string controllerId,
        Guid mountId = default) =>
        new(
            agentId,
            slotId,
            "character",
            1,
            "team",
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

    private static TournamentSessionSnapshot CreateSnapshot() =>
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
            Array.Empty<string>(),
            Array.Empty<TournamentContestantData>(),
            Array.Empty<string>(),
            Array.Empty<TournamentPlayerChoiceData>(),
            Array.Empty<TournamentRoundData>(),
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
