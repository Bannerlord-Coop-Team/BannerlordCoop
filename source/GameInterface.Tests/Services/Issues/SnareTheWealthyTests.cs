using GameInterface.Services.Issues.Quests.SnareTheWealthy;
using ProtoBuf;
using System.IO;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.BattleSideEnum;
using Branch = GameInterface.Services.Issues.Quests.SnareTheWealthy.SnareTheWealthyBranch;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks all seven endings, including retreat and a battle without the escort.</summary>
public class SnareTheWealthyTests
{
    [Fact]
    public void ChoiceRoundTripsWithTheIssueThatStartedTheEncounter()
    {
        const SnareTheWealthyAction action = SnareTheWealthyAction.BetrayBoth;
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, new RequestSnareTheWealthyAction("giver", "issue", action));
        stream.Position = 0;
        var received = Serializer.Deserialize<RequestSnareTheWealthyAction>(stream);
        Assert.Equal("giver", received.IssueOwnerId);
        Assert.Equal("issue", received.IssueId);
        Assert.Equal(action, received.Action);
    }

    [Theory]
    // Choice, owner, caravan, gang, winner, owner still fighting, branch.
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Defender, true, (int)Branch.RobbedCaravan)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Defender, true, (int)Branch.SavedCaravan)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Attacker, Attacker, Defender, true, (int)Branch.TookEverything)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Attacker, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Attacker, true, (int)Branch.LostWithCaravan)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Attacker, Attacker, Attacker, true, (int)Branch.LostAgainstBoth)]
    [InlineData((int)Choice.None, Attacker, None, None, Attacker, true, (int)Branch.LostEscort)]
    [InlineData((int)Choice.None, Defender, Defender, Attacker, Defender, true, (int)Branch.LostEscort)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, None, Defender, true, (int)Branch.LostEscort)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Defender, false, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.SidedWithGang, Defender, Defender, Attacker, Defender, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Defender, Attacker, Defender, true, (int)Branch.LostAgainstBoth)]
    [InlineData((int)Choice.SidedWithCaravan, None, Defender, Attacker, Defender, false, (int)Branch.LostWithCaravan)]
    public void BattleEndsInTheBranchForTheChoiceSidesAndWinner(int choice, BattleSideEnum owner,
        BattleSideEnum caravan, BattleSideEnum gang, BattleSideEnum winner, bool stillFighting, int expected)
    {
        var result = SnareTheWealthyBattleService.Classify((Choice)choice, owner, caravan, gang, winner, stillFighting);
        Assert.Equal((Branch)expected, result);
    }
}
