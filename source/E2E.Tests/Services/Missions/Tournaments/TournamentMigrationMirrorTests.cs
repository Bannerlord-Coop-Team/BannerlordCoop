using System.Reflection;
using Common.Messaging;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Tournaments.Data;
using Missions;
using Missions.Tournaments;
using Missions.Tournaments.Messages;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Tournaments;

public class TournamentMigrationMirrorTests : MissionTestEnvironment
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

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
            var (riderId, rider, mountId, mount) = SpawnMountedFighter(mock, controller, registry);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            riderMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;

            TransferAndAssertMount(controller, registry, mountId);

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
            var (riderId, rider, mountId, mount) = SpawnMountedFighter(mock, controller, registry);
            Assert.Same(rider, mount.RiderAgent);

            newHost.Resolve<IMessageBroker>().Publish(this, new NetworkTournamentAgentKnockedOut(
                "session", "match", 1, "old-host", 1, riderId, null, 0));
            Assert.False(registry.TryGetAgentInfo(riderId, out _));
            Assert.False(rider.IsActive());

            TransferAndAssertMount(controller, registry, mountId);

            Assert.Null(mount.RiderAgent);
        });
    }

    private static (Guid RiderId, Agent Rider, Guid MountId, Agent Mount) SpawnMountedFighter(
        MockMission mock, CoopTournamentController controller, INetworkAgentRegistry registry)
    {
        SetHost(controller, "old-host", 1);
        Guid riderId = Guid.NewGuid();
        Agent rider = mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
        Assert.True(registry.TryRegisterAgent("old-host", riderId, rider));
        Agent mount = mock.SpawnMount(rider);
        Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
        mountMirror.MaximumSpeedLimit = 0f;
        mountMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;
        Guid mountId = Guid.NewGuid();
        Assert.True(registry.TryRegisterAgent("old-host", mountId, mount));

        var spawn = new TournamentAgentSpawnData(
            riderId, "slot", "character", 1, "team", 1, null, "old-host",
            Array.Empty<EquipmentElement>(), Vec3.Zero, new Vec2(0, 1), 100,
            mountId, null, 0, Array.Empty<EquipmentElement>(), 100);
        var manifest = new TournamentSpawnManifestData("session", "match", 1, 1, 1, new[] { spawn });
        typeof(CoopTournamentController).GetField("latestManifest", Flags).SetValue(controller, manifest);
        return (riderId, rider, mountId, mount);
    }

    private static void SetHost(CoopTournamentController controller, string host, long revision)
    {
        Assert.True(controller.Session.TryApplyState(
            "session", "mission", revision, 1, "match", host, Array.Empty<string>()));
        var npc = new TournamentContestantData("slot", "character", 1, null, "Fighter", false, false, true, null);
        var snapshot = new TournamentSessionSnapshot(
            "session", "mission", "town", "scene", null, TournamentSessionPhase.LiveMatch,
            revision, 1, "match", host, Array.Empty<string>(), new[] { npc }, Array.Empty<string>(),
            Array.Empty<TournamentPlayerChoiceData>(), Array.Empty<TournamentRoundData>(),
            0, 0, 0, false, false, null);
        typeof(CoopTournamentController).GetField("snapshot", Flags).SetValue(controller, snapshot);
    }

    private static void TransferAndAssertMount(
        CoopTournamentController controller, INetworkAgentRegistry registry, Guid mountId)
    {
        SetHost(controller, "new-host", 2);
        typeof(CoopTournamentController).GetMethod("TransferPreviousHostAgents", Flags)
            .Invoke(controller, new object[] { "old-host" });

        Assert.True(registry.TryGetAgentInfo(mountId, out var mountInfo));
        Assert.Equal("new-host", mountInfo.CurrentAuthority);
        Assert.True(mountInfo.Agent.IsActive());
        Assert.True(AgentMirror.TryGet(mountInfo.Agent, out var mountMirror));
        Assert.Equal(AgentControllerType.AI, mountMirror.Controller);
        Assert.Equal(-1f, mountMirror.MaximumSpeedLimit);
        Assert.Equal(1, mountMirror.SetMaximumSpeedLimitCalls);
        Assert.Equal(AgentMovementLockedState.None, mountMirror.MovementLockedState);
    }
}
