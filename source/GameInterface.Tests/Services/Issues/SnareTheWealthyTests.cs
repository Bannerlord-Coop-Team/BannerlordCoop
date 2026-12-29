using GameInterface.Services.Issues.Quests.SnareTheWealthy;
using ProtoBuf;
using System.IO;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.BattleSideEnum;
using Branch = GameInterface.Services.Issues.Quests.SnareTheWealthy.SnareTheWealthyBranch;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks all seven endings, including retreat, a lost ally and a battle without the escort.</summary>
public class SnareTheWealthyTests
{
    [Theory]
    [InlineData(SnareTheWealthyAction.SideWithGang)]
    [InlineData(SnareTheWealthyAction.SideWithCaravan)]
    [InlineData(SnareTheWealthyAction.BetrayBoth)]
    public void ChoiceRoundTripsWithTheIssueThatStartedTheEncounter(SnareTheWealthyAction action)
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, new RequestSnareTheWealthyAction("giver", "issue", action));
        stream.Position = 0;
        var received = Serializer.Deserialize<RequestSnareTheWealthyAction>(stream);
        Assert.Equal("giver", received.IssueOwnerId);
        Assert.Equal("issue", received.IssueId);
        Assert.Equal(action, received.Action);
    }

    [Theory]
    // Choice, owner, caravan, gang, winner, owner still fighting, ally survived, branch.
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Defender, true, true, (int)Branch.RobbedCaravan)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Defender, true, true, (int)Branch.SavedCaravan)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Attacker, Attacker, Defender, true, true, (int)Branch.TookEverything)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Attacker, true, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Attacker, true, true, (int)Branch.LostWithCaravan)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Attacker, Attacker, Attacker, true, true, (int)Branch.LostAgainstBoth)]
    [InlineData((int)Choice.None, Attacker, None, None, Attacker, true, false, (int)Branch.LostEscort)]
    [InlineData((int)Choice.None, None, Defender, None, Defender, false, false, (int)Branch.LostEscort)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Defender, false, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Defender, true, false, (int)Branch.LostWithCaravan)]
    [InlineData((int)Choice.SidedWithGang, Defender, Defender, Attacker, Defender, true, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Defender, Attacker, Defender, true, true, (int)Branch.LostAgainstBoth)]
    [InlineData((int)Choice.SidedWithCaravan, None, Defender, Attacker, Defender, false, true, (int)Branch.LostWithCaravan)]
    public void VictoryRequiresTheChosenSidesAndSurvivors(int choice, BattleSideEnum owner, BattleSideEnum caravan,
        BattleSideEnum gang, BattleSideEnum winner, bool stillFighting, bool allySurvived, int expected)
    {
        var result = SnareTheWealthyFinalizationProofStrategy.Classify((Choice)choice, owner, caravan, gang, winner,
            stillFighting, allySurvived);
        Assert.Equal((Branch)expected, result);
    }
}
