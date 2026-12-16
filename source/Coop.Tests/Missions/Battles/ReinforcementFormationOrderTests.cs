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
    [InlineData((int)JoinedTeam.Other, true, false, false)]
    [InlineData((int)JoinedTeam.Other, true, false, true)]
    [InlineData((int)JoinedTeam.Other, true, true, false)]
    [InlineData((int)JoinedTeam.Other, true, true, true)]
    [InlineData((int)JoinedTeam.Other, false, false, false)]
    [InlineData((int)JoinedTeam.Other, false, false, true)]
    [InlineData((int)JoinedTeam.Other, false, true, false)]
    [InlineData((int)JoinedTeam.Other, false, true, true)]
    // Host hero dead, knocked out or not spawned.
    [InlineData((int)JoinedTeam.Player, false, false, false)]
    [InlineData((int)JoinedTeam.Player, false, false, true)]
    [InlineData((int)JoinedTeam.Player, false, true, false)]
    [InlineData((int)JoinedTeam.Player, false, true, true)]
    // Already AI-controlled: delegated by the player, emptied mid-battle, or a sergeant's other formations.
    [InlineData((int)JoinedTeam.Player, true, true, false)]
    [InlineData((int)JoinedTeam.Player, true, true, true)]
    public void FormationNotCommandedByLocalPlayer_DelegatesAndCharges(
        int team, bool localCommanderActive, bool isAIControlled, bool wasEmptyBeforeBatch)
    {
        var action = ReinforcementFielder.ClassifyJoinedFormation(
            (JoinedTeam)team, localCommanderActive, isAIControlled, wasEmptyBeforeBatch);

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

    // Both team flags are true only when PlayerAllyTeam is stale and equals PlayerTeam.
    [Theory]
    [InlineData(true, true, false, (int)JoinedTeam.PlayerAlly)]
    [InlineData(true, true, true, (int)JoinedTeam.Player)]
    [InlineData(false, true, false, (int)JoinedTeam.PlayerAlly)]
    [InlineData(false, true, true, (int)JoinedTeam.PlayerAlly)]
    [InlineData(true, false, false, (int)JoinedTeam.Player)]
    [InlineData(true, false, true, (int)JoinedTeam.Player)]
    [InlineData(false, false, false, (int)JoinedTeam.Other)]
    [InlineData(false, false, true, (int)JoinedTeam.Other)]
    public void ResolveJoinedTeam_OccupiedFormationOnBothTeamsKeepsTheAllyRule(
        bool onPlayerTeam, bool onPlayerAllyTeam, bool wasEmptyBeforeBatch, int expectedTeam)
    {
        Assert.Equal((JoinedTeam)expectedTeam,
            ReinforcementFielder.ResolveJoinedTeam(onPlayerTeam, onPlayerAllyTeam, wasEmptyBeforeBatch));
    }
}
