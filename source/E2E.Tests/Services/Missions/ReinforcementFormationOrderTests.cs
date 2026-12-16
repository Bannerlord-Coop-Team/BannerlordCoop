using E2E.Tests.Environment.MockEngine;
using Missions.Battles;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// #3462: the host's own and army troops join formations the host commands. A batch leaves an occupied one under the
/// player's order and charges an empty one without turning Delegate Command on.
/// A test that sets a Charge runs inside a mock mission, because MovementOrder's type initializer reads Mission.Current.
/// </summary>
public class ReinforcementFormationOrderTests : MissionTestEnvironment
{
    public ReinforcementFormationOrderTests(ITestOutputHelper output) : base(output, numClients: 1) { }

    [Fact]
    public void TroopsJoiningAnOccupiedPlayerFormation_KeepThePlayersOrder()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var formation = new MockTeam(BattleSideEnum.Attacker).GetFormation(FormationClass.Infantry);

            var action = ReinforcementFielder.ApplyJoinedFormation(
                formation.Shell, onLocalPlayerTeam: true, onPlayerAllyTeam: false, localCommanderActive: true,
                wasEmptyBeforeBatch: false);

            Assert.Equal(ReinforcementFielder.JoinedFormationAction.KeepPlayerOrder, action);
            Assert.False(formation.IsAIControlled);
            Assert.False(formation.MovementOrderSet);
        });
    }

    [Fact]
    public void FirstTroopsInAnEmptyPlayerFormation_ChargeWithoutDelegating()
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        client.Call(() =>
        {
            fixture.CreateMission(client);
            var formation = new MockTeam(BattleSideEnum.Attacker).GetFormation(FormationClass.Infantry);

            var action = ReinforcementFielder.ApplyJoinedFormation(
                formation.Shell, onLocalPlayerTeam: true, onPlayerAllyTeam: false, localCommanderActive: true,
                wasEmptyBeforeBatch: true);

            Assert.Equal(ReinforcementFielder.JoinedFormationAction.ChargeWithoutDelegating, action);
            Assert.True(formation.MovementOrderSet);
            Assert.Equal(MovementOrder.MovementOrderEnum.Charge, formation.Order);
            Assert.False(formation.IsAIControlled);
        });
    }

    // Count right after the first add: 1 is only the new troop, 2 means the formation already had a unit.
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void FirstAdd_RecordsWhetherFormationWasEmptyBeforeBatch(int countAfterFirstAdd, bool expectedEmpty)
    {
        using var fixture = new MissionEngineFixture();
        var formation = new MockTeam(BattleSideEnum.Attacker).GetFormation(FormationClass.Infantry).Shell;
        var joinedFormations = new Dictionary<Formation, bool>();

        ReinforcementFielder.RecordJoinedFormation(joinedFormations, formation, countAfterFirstAdd);

        Assert.Equal(expectedEmpty, joinedFormations[formation]);
    }

    [Fact]
    public void LaterAddsInBatch_KeepFirstAddsAnswer()
    {
        using var fixture = new MissionEngineFixture();
        var formation = new MockTeam(BattleSideEnum.Attacker).GetFormation(FormationClass.Infantry).Shell;
        var joinedFormations = new Dictionary<Formation, bool>();

        ReinforcementFielder.RecordJoinedFormation(joinedFormations, formation, countAfterAdd: 1);
        ReinforcementFielder.RecordJoinedFormation(joinedFormations, formation, countAfterAdd: 2);

        Assert.True(Assert.Single(joinedFormations).Value);
    }
}
