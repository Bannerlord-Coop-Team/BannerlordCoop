using E2E.Tests.Environment.MockEngine;
using Missions.Battles;
using Moq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// #2506: which team the battle team resolver gives a reinforcement. It needs the mission fixture because it reads
/// <c>Mission.Current</c>.
/// </summary>
public class BattleTeamResolverTests : MissionTestEnvironment
{
    public BattleTeamResolverTests(ITestOutputHelper output) : base(output, numClients: 1) { }

    [Fact]
    public void ResolveReinforcementTeam_LeavesTheEnemySidesTeamUnchanged()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            var mission = fixture.CreateMission(client);
            mission.PlayerTeam = mission.AttackerTeam;
            var enemy = mission.AddTeam(BattleSideEnum.Defender);
            var resolver = client.Resolve<IBattleTeamResolver>();

            Assert.Same(enemy, resolver.ResolveReinforcementTeam(enemy, Mock.Of<IAgentOriginBase>()));
        });
    }
}
