using System.Reflection;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Tournaments.Data;
using Missions;
using Missions.Tournaments;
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
            Guid riderId = Guid.NewGuid();
            Agent rider = mock.SpawnAgent(
                new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            riderMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;
            Assert.True(registry.TryRegisterAgent("old-host", riderId, rider));

            TransferAndAssertMount(newHost.Resolve<CoopTournamentController>(), registry, riderId, mock.SpawnMount(rider));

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
            Guid removedRiderId = Guid.NewGuid();

            TransferAndAssertMount(newHost.Resolve<CoopTournamentController>(), registry, removedRiderId, mock.SpawnMount());
        });
    }

    private static void TransferAndAssertMount(
        CoopTournamentController controller,
        INetworkAgentRegistry registry,
        Guid riderId,
        Agent mount)
    {
        Assert.True(controller.Session.TryApplyState(
            "session", "mission", 1, 1, "match", "new-host", Array.Empty<string>()));
        Assert.True(AgentMirror.TryGet(mount, out var mountMirror));
        mountMirror.MaximumSpeedLimit = 0f;
        mountMirror.MovementLockedState = AgentMovementLockedState.FrameLocked;
        Guid mountId = Guid.NewGuid();
        Assert.True(registry.TryRegisterAgent("old-host", mountId, mount));

        var npc = new TournamentContestantData("slot", "character", 1, null, "Fighter", false, false, true, null);
        var snapshot = new TournamentSessionSnapshot(
            "session", "mission", "town", "scene", null, TournamentSessionPhase.LiveMatch,
            1, 1, "match", "new-host", Array.Empty<string>(), new[] { npc }, Array.Empty<string>(),
            Array.Empty<TournamentPlayerChoiceData>(), Array.Empty<TournamentRoundData>(),
            0, 0, 0, false, false, null);
        var spawn = new TournamentAgentSpawnData(
            riderId, "slot", "character", 1, "team", 1, null, "old-host",
            Array.Empty<EquipmentElement>(), Vec3.Zero, new Vec2(0, 1), 100,
            mountId, null, 0, Array.Empty<EquipmentElement>(), 100);
        var manifest = new TournamentSpawnManifestData("session", "match", 1, 1, 1, new[] { spawn });
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(CoopTournamentController);
        type.GetField("snapshot", flags).SetValue(controller, snapshot);
        type.GetField("latestManifest", flags).SetValue(controller, manifest);

        type.GetMethod("TransferPreviousHostAgents", flags).Invoke(controller, new object[] { "old-host" });

        Assert.True(registry.TryGetAgentInfo(mountId, out var mountInfo));
        Assert.Equal("new-host", mountInfo.CurrentAuthority);
        Assert.Equal(AgentControllerType.AI, mountMirror.Controller);
        Assert.Equal(-1f, mountMirror.MaximumSpeedLimit);
        Assert.Equal(1, mountMirror.SetMaximumSpeedLimitCalls);
        Assert.Equal(AgentMovementLockedState.None, mountMirror.MovementLockedState);
    }
}
