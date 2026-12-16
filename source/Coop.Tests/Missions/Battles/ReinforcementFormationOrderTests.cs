using Missions.Battles;
using Xunit;
using JoinedFormationAction = Missions.Battles.ReinforcementFielder.JoinedFormationAction;
using JoinedTeam = Missions.Battles.ReinforcementFielder.JoinedTeam;

namespace Coop.Tests.Missions.Battles;

/// <summary>
/// #3462: a fielding batch hands one of the host's formations to the AI only when the local player isn't commanding it.
/// Independent allies join PlayerAllyTeam formations instead, where an occupied one keeps its order (#2506).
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
            onLocalPlayerTeam ? JoinedTeam.Player : JoinedTeam.Other, localCommanderActive, isAIControlled,
            wasEmptyBeforeBatch);

        Assert.Equal(JoinedFormationAction.DelegateAndCharge, action);
    }

    // The action is passed by name: a public test method can't take the internal enum.
    [Theory]
    [InlineData(true, nameof(JoinedFormationAction.DelegateAndCharge))]
    [InlineData(false, nameof(JoinedFormationAction.KeepAllyOrder))]
    public void AllyFormation_KeepsItsOrderOnlyWhenOccupied(bool wasEmptyBeforeBatch, string expectedAction)
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            JoinedTeam.PlayerAlly, localCommanderActive: true, isAIControlled: true, wasEmptyBeforeBatch);

        Assert.Equal(expectedAction, action.ToString());
    }

    [Fact]
    public void PlayerCommandedFormationWithUnits_KeepsPlayerOrder()
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            JoinedTeam.Player, localCommanderActive: true, isAIControlled: false, wasEmptyBeforeBatch: false);

        Assert.Equal(JoinedFormationAction.KeepPlayerOrder, action);
    }

    [Fact]
    public void PlayerCommandedEmptyFormation_ChargesWithoutDelegating()
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            JoinedTeam.Player, localCommanderActive: true, isAIControlled: false, wasEmptyBeforeBatch: true);

        Assert.Equal(JoinedFormationAction.ChargeWithoutDelegating, action);
    }
}
