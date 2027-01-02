using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions;
using Missions.Agents.Patches;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Checks which <see cref="Agent.Die"/> calls <see cref="PuppetDeathPatch"/> lets through in a co-op battle.</summary>
public class PuppetDeathPatchTests : MissionTestEnvironment
{
    public PuppetDeathPatchTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Die_ReachesVanilla_ForOwnAgentsAndReplayedDeathsOnly()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        SetControllerId(client, "me");
        string missionInstanceId = Guid.NewGuid().ToString();
        var harmony = new Harmony($"{nameof(PuppetDeathPatchTests)}.{Guid.NewGuid()}");

        BattleSpawnGate.BeginBattle(missionInstanceId);
        try
        {
            var registration = Assert.Single(
                MissionModule.CreatePatchCategoryRegistrations(),
                candidate => candidate.Category == MissionModule.PuppetDeathPatchCategory);
            registration.Apply(harmony);

            client.Call(() =>
            {
                MockMission mission = CreateConnectedMission(fixture, client, missionInstanceId);
                var registry = client.Resolve<INetworkAgentRegistry>();
                BasicCharacterObject character = Game.Current.PlayerTroop;
                Agent own = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
                Agent puppet = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent("me", Guid.NewGuid(), own));
                Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), puppet));

                // The fixture's Die mock stands in for the engine call and counts the kills that reach it.
                Assert.True(AgentMirror.TryGet(own, out var ownMirror));
                Assert.True(AgentMirror.TryGet(puppet, out var puppetMirror));

                puppet.Die(new Blow(own.Index));
                Assert.Equal(0, puppetMirror.DieCalls);

                own.Die(new Blow(puppet.Index));
                Assert.Equal(1, ownMirror.DieCalls);

                BattleSpawnGate.RunWithReplicatedDeath(puppet, own, default, AgentState.Killed, () => puppet.Die(new Blow(own.Index)));
                Assert.Equal(1, puppetMirror.DieCalls);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            BattleSpawnGate.EndBattle();
        }
    }
}
