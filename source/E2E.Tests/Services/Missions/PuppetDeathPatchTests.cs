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
    private static readonly List<Agent> VanillaDeaths = new List<Agent>();

    public PuppetDeathPatchTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Die_ReachesVanilla_ForOwnAgentsAndReplayedDeathsOnly()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        SetControllerId(client, "me");
        string missionInstanceId = Guid.NewGuid().ToString();
        var harmony = new Harmony($"{nameof(PuppetDeathPatchTests)}.{Guid.NewGuid()}");
        VanillaDeaths.Clear();

        BattleSpawnGate.BeginBattle(missionInstanceId);
        try
        {
            var registration = Assert.Single(
                MissionModule.CreatePatchCategoryRegistrations(),
                candidate => candidate.Category == MissionModule.PuppetDeathPatchCategory);
            registration.Apply(harmony);
            // Runs last in place of vanilla's body, which calls the engine, so a skipped death never reaches it.
            harmony.Patch(
                AccessTools.Method(typeof(Agent), nameof(Agent.Die)),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(PuppetDeathPatchTests), nameof(RecordVanillaDeath)), Priority.Last));

            client.Call(() =>
            {
                MockMission mission = CreateConnectedMission(fixture, client, missionInstanceId);
                var registry = client.Resolve<INetworkAgentRegistry>();
                BasicCharacterObject character = Game.Current.PlayerTroop;
                Agent own = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.AI));
                Agent puppet = mission.SpawnAgent(new AgentBuildData(character).Controller(AgentControllerType.None));
                Assert.True(registry.TryRegisterAgent("me", Guid.NewGuid(), own));
                Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), puppet));

                puppet.Die(new Blow(own.Index));
                Assert.Empty(VanillaDeaths);

                own.Die(new Blow(puppet.Index));
                Assert.Same(own, Assert.Single(VanillaDeaths));

                BattleSpawnGate.RunWithReplicatedDeath(puppet, own, default, AgentState.Killed, () => puppet.Die(new Blow(own.Index)));
                Assert.Equal(2, VanillaDeaths.Count);
                Assert.Same(puppet, VanillaDeaths[1]);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            BattleSpawnGate.EndBattle();
        }
    }

    private static bool RecordVanillaDeath(Agent __instance)
    {
        VanillaDeaths.Add(__instance);
        return false;
    }
}
