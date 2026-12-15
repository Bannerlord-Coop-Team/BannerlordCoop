using System.Reflection;
using Common.Messaging;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Tournaments.Data;
using LiteNetLib;
using Missions;
using Missions.Agents.Packets;
using Missions.Messages;
using Missions.Services.Network;
using Missions.Tournaments;
using Missions.Tournaments.Messages;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Tournaments;

public class TournamentMigrationMirrorTests : MissionTestEnvironment
{
    public TournamentMigrationMirrorTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void HostMigration_TransfersRiderAndMountToNewHost()
    {
        using var fixture = new MissionEngineFixture();
        var newHost = Clients.First();
        SetControllerId(newHost, "new-host");

        newHost.Call(() =>
        {
            var mock = fixture.CreateMission(newHost);
            var registry = newHost.Resolve<INetworkAgentRegistry>();
            var controller = newHost.Resolve<CoopTournamentController>();
            var (riderId, rider, mountId, mount) = StageOldHostMountedFighter(mock, controller, registry);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            riderMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            mountMirror.MaximumSpeedLimit = 0f;
            mountMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;

            MigrateToNewHost(controller);
            newHost.Resolve<ICoopMissionComponent>().AgentMovementHandler.PollMovement(0f);

            AssertMountRunsUnderNewHostAi(registry, mountId);
            Assert.Same(rider, mount.RiderAgent);
            Assert.True(registry.TryGetAgentInfo(riderId, out var riderInfo));
            Assert.Equal("new-host", riderInfo.CurrentAuthority);
            Assert.Equal(AgentControllerType.AI, riderMirror.Controller);
            Assert.Equal(AgentMovementLockedState.None, riderMirror.MovementLockedState);
        });
    }

    [Fact]
    public void HostMigration_TransfersLivingMountAfterRiderKnockout()
    {
        using var fixture = new MissionEngineFixture();
        var newHost = Clients.First();
        SetControllerId(newHost, "new-host");

        newHost.Call(() =>
        {
            var mock = fixture.CreateMission(newHost);
            var registry = newHost.Resolve<INetworkAgentRegistry>();
            var controller = newHost.Resolve<CoopTournamentController>();
            var (riderId, rider, mountId, mount) = StageOldHostMountedFighter(mock, controller, registry);
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            mountMirror.MaximumSpeedLimit = 0f;
            mountMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;
            Assert.Same(rider, mount.RiderAgent);

            newHost.Resolve<IMessageBroker>().Publish(this, new NetworkTournamentAgentKnockedOut(
                "session", "match", 1, "old-host", 1, riderId, null, 0));
            Assert.False(registry.TryGetAgentInfo(riderId, out _));
            Assert.False(rider.IsActive());

            MigrateToNewHost(controller);
            newHost.Resolve<ICoopMissionComponent>().AgentMovementHandler.PollMovement(0f);

            AssertMountRunsUnderNewHostAi(registry, mountId);
            Assert.Null(mount.RiderAgent);
        });
    }

    [Fact]
    public void HostMigration_TransfersKnockedOutPlayersHorse_AndLateObserverAcceptsItsMovement()
    {
        using var fixture = new MissionEngineFixture();
        var clients = Clients.ToArray();
        var newHost = clients[0];
        var lateObserver = clients[1];
        SetControllerId(newHost, "new-host");
        SetControllerId(lateObserver, "late");
        Guid riderId = Guid.Empty;
        Guid mountId = Guid.Empty;
        long newHostRevision = 0;

        newHost.Call(() =>
        {
            var mock = fixture.CreateMission(newHost);
            var registry = newHost.Resolve<INetworkAgentRegistry>();
            var controller = newHost.Resolve<CoopTournamentController>();
            (riderId, _, mountId, Agent mount) =
                StageOldHostMountedFighter(mock, controller, registry, playerId: "victim");
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            mountMirror.MaximumSpeedLimit = 0f;
            mountMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;
            newHost.Resolve<IMessageBroker>().Publish(this, new NetworkTournamentAgentKnockedOut(
                "session", "match", 1, "victim", 1, riderId, null, 0));
            Assert.True(registry.TryGetAgentInfo(mountId, out var heldMount));
            Assert.Equal("old-host", heldMount.CurrentAuthority);

            MigrateToNewHost(controller, playerId: "victim");
            newHost.Resolve<ICoopMissionComponent>().AgentMovementHandler.PollMovement(0f);

            AssertMountRunsUnderNewHostAi(registry, mountId);
            Assert.Null(mount.RiderAgent);
            Assert.True(registry.TryGetAgentInfo(mountId, out var newHostMount));
            newHostRevision = newHostMount.AuthorityRevision;
        });

        lateObserver.Call(() =>
        {
            var mock = CreateMovementMission(fixture, lateObserver);
            var registry = lateObserver.Resolve<INetworkAgentRegistry>();
            var controller = lateObserver.Resolve<CoopTournamentController>();
            var broker = lateObserver.Resolve<IMessageBroker>();
            // The new host is already in the mission when the observer joins.
            NetPeer sender = NetPeerExtensions.CreatePeer();
            broker.Publish(this, new NetworkMissionPeerEntered("new-host", "movement-test"));
            lateObserver.Resolve<IMissionContext>().MapPeer("new-host", sender);
            SetHost(controller, "new-host", 2, "victim");
            SetField(controller, "latestManifest", CreateManifest(riderId, mountId, "victim"));
            // A late joiner spawns the manifest's rider and horse under the rider's player.
            Agent rider = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Agent mount = mock.SpawnMount(rider);
            Assert.True(registry.TryRegisterAgent("victim", riderId, rider));
            Assert.True(registry.TryRegisterAgent("victim", mountId, mount));

            var horse = new TournamentAgentRuntimeData(
                mountId, 100, Array.Empty<TournamentMissionWeaponData>(), null, "new-host", newHostRevision);
            broker.Publish(this, new NetworkTournamentRuntimeState(
                "session", "match", 2, "new-host", 1, Array.Empty<TournamentTeamScoreData>(),
                new[] { horse }, Array.Empty<TournamentWorldItemRuntimeData>()));
            Assert.True(registry.TryGetAgentInfo(mountId, out var lateMount));
            Assert.Equal("new-host", lateMount.CurrentAuthority);
            Assert.Equal(newHostRevision, lateMount.AuthorityRevision);

            Agent source = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(source, out var sourceMirror));
            sourceMirror.RealGlobalVelocity = new Vec3(3f, 4f, 0f);
            lateObserver.SimulatePacket(sender, new MountMovementPacket(
                new[] { mountId }, new[] { new AgentMountData(source, mountId) }, "new-host",
                new[] { newHostRevision }, sampleSequence: 1));
            // An applied sample caps the puppet horse at the new host's horse speed.
            Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
            Assert.Equal(5f, mountMirror.MaximumSpeedLimit);
        });
    }

    private static (Guid RiderId, Agent Rider, Guid MountId, Agent Mount) StageOldHostMountedFighter(
        MockMission mock, CoopTournamentController controller, INetworkAgentRegistry registry, string playerId = null)
    {
        SetHost(controller, "old-host", 1, playerId);
        string owner = playerId ?? "old-host";
        Guid riderId = Guid.NewGuid();
        Agent rider = mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
        Assert.True(registry.TryRegisterAgent(owner, riderId, rider));
        Agent mount = mock.SpawnMount(rider);
        Guid mountId = Guid.NewGuid();
        Assert.True(registry.TryRegisterAgent(owner, mountId, mount));
        SetField(controller, "latestManifest", CreateManifest(riderId, mountId, owner));
        return (riderId, rider, mountId, mount);
    }

    private static TournamentSpawnManifestData CreateManifest(Guid riderId, Guid mountId, string owner)
    {
        var spawn = new TournamentAgentSpawnData(
            riderId, "slot", "character", 1, "team", 1, null, owner,
            Array.Empty<EquipmentElement>(), Vec3.Zero, new Vec2(0, 1), 100,
            mountId, null, 0, Array.Empty<EquipmentElement>(), 100);
        return new TournamentSpawnManifestData("session", "match", 1, 1, 1, new[] { spawn });
    }

    private static void SetHost(CoopTournamentController controller, string host, long revision, string playerId)
    {
        Assert.True(controller.Session.TryApplyState(
            "session", "mission", revision, 1, "match", host, Array.Empty<string>()));
        var fighter = new TournamentContestantData(
            "slot", "character", 1, playerId, "Fighter", playerId != null, false, true, null);
        var snapshot = new TournamentSessionSnapshot(
            "session", "mission", "town", "scene", null, TournamentSessionPhase.LiveMatch,
            revision, 1, "match", host, Array.Empty<string>(), new[] { fighter }, Array.Empty<string>(),
            Array.Empty<TournamentPlayerChoiceData>(), Array.Empty<TournamentRoundData>(),
            0, 0, 0, false, false, null);
        SetField(controller, "snapshot", snapshot);
    }

    private static void MigrateToNewHost(CoopTournamentController controller, string playerId = null)
    {
        SetHost(controller, "new-host", 2, playerId);
        controller.TransferPreviousHostAgents("old-host");
    }

    private static void AssertMountRunsUnderNewHostAi(INetworkAgentRegistry registry, Guid mountId)
    {
        Assert.True(registry.TryGetAgentInfo(mountId, out var mountInfo));
        Assert.Equal("new-host", mountInfo.CurrentAuthority);
        Assert.True(mountInfo.Agent.IsActive());
        Assert.True(AgentMirror.TryGet(mountInfo.Agent, out var mountMirror));
        Assert.Equal(AgentControllerType.AI, mountMirror.Controller);
        Assert.Equal(-1f, mountMirror.MaximumSpeedLimit);
        Assert.Single(mountMirror.Components.OfType<CommonAIComponent>());
        Assert.Equal(AgentMovementLockedState.None, mountMirror.MovementLockedState);
    }

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(target, value);
    }
}
