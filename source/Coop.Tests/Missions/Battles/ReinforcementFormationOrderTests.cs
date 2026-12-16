using Missions.Battles;
using Xunit;
using JoinedFormationAction = Missions.Battles.ReinforcementFielder.JoinedFormationAction;

namespace Coop.Tests.Missions.Battles;

/// <summary>
/// #3462: late and recovered troops land in the host's own formations, so a fielding batch must only hand a
/// formation to the AI when the local player is not commanding it. Independent allies join PlayerAllyTeam
/// formations, where an occupied one keeps its order (#2506).
/// </summary>
public class ReinforcementFormationOrderTests
{
    [Theory]
    // Enemy team: nobody local commands it.
    [InlineData(false, true, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, false)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, true, true)]
    // Host hero dead, knocked out or not spawned.
    [InlineData(true, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, true, true)]
    // Already AI-controlled: delegated by the player, emptied mid-battle, or a sergeant's other formations.
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    public void FormationNotCommandedByLocalPlayer_DelegatesAndCharges(
        bool onLocalPlayerTeam, bool localCommanderActive, bool isAIControlled, bool wasEmptyBeforeBatch)
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            onLocalPlayerTeam, onPlayerAllyTeam: false, localCommanderActive, isAIControlled, wasEmptyBeforeBatch);

        Assert.Equal(JoinedFormationAction.DelegateAndCharge, action);
    }

    [Fact]
    public void EmptyAllyFormation_DelegatesAndCharges()
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            onLocalPlayerTeam: false, onPlayerAllyTeam: true, localCommanderActive: true, isAIControlled: true,
            wasEmptyBeforeBatch: true);

        Assert.Equal(JoinedFormationAction.DelegateAndCharge, action);
    }

    [Fact]
    public void OccupiedAllyFormation_KeepsAllyOrder()
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            onLocalPlayerTeam: false, onPlayerAllyTeam: true, localCommanderActive: true, isAIControlled: true,
            wasEmptyBeforeBatch: false);

        Assert.Equal(JoinedFormationAction.KeepAllyOrder, action);
    }

    [Fact]
    public void PlayerCommandedFormationWithUnits_KeepsPlayerOrder()
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            onLocalPlayerTeam: true, onPlayerAllyTeam: false, localCommanderActive: true, isAIControlled: false,
            wasEmptyBeforeBatch: false);

        Assert.Equal(JoinedFormationAction.KeepPlayerOrder, action);
    }

    [Fact]
    public void PlayerCommandedEmptyFormation_ChargesWithoutDelegating()
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            onLocalPlayerTeam: true, onPlayerAllyTeam: false, localCommanderActive: true, isAIControlled: false,
            wasEmptyBeforeBatch: true);

        Assert.Equal(JoinedFormationAction.ChargeWithoutDelegating, action);
    }
}
