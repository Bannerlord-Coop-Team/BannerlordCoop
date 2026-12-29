using Common.Util;
using GameInterface.Services.Issues.Quests.SnareTheWealthy;
using ProtoBuf;
using System.IO;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.BattleSideEnum;
using Branch = GameInterface.Services.Issues.Quests.SnareTheWealthy.SnareTheWealthyBranch;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks all seven endings, including retreat, an eliminated ally and a battle without the escort.</summary>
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
    // Choice, owner, caravan, gang, winner, owner still fighting, branch.
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Defender, true, (int)Branch.RobbedCaravan)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Defender, true, (int)Branch.SavedCaravan)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Attacker, Attacker, Defender, true, (int)Branch.TookEverything)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Attacker, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.SidedWithCaravan, Defender, Defender, Attacker, Attacker, true, (int)Branch.LostWithCaravan)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Attacker, Attacker, Attacker, true, (int)Branch.LostAgainstBoth)]
    [InlineData((int)Choice.None, Attacker, None, None, Attacker, true, (int)Branch.LostEscort)]
    [InlineData((int)Choice.None, None, Defender, None, Defender, false, (int)Branch.LostEscort)]
    [InlineData((int)Choice.SidedWithGang, Defender, Attacker, Defender, Defender, false, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.SidedWithGang, Defender, Defender, Attacker, Defender, true, (int)Branch.LostWithGang)]
    [InlineData((int)Choice.BetrayedBoth, Defender, Defender, Attacker, Defender, true, (int)Branch.LostAgainstBoth)]
    [InlineData((int)Choice.SidedWithCaravan, None, Defender, Attacker, Defender, false, (int)Branch.LostWithCaravan)]
    public void VictoryRequiresTheChosenSidesEvenWhenTheAllyHasNoTroopsLeft(int choice, BattleSideEnum owner,
        BattleSideEnum caravan, BattleSideEnum gang, BattleSideEnum winner, bool stillFighting, int expected)
    {
        var battle = ObjectHelper.SkipConstructor<MapEvent>();
        battle._battleState = winner == Defender ? BattleState.DefenderVictory : BattleState.AttackerVictory;
        PartyBase Participant(BattleSideEnum side)
        {
            var party = ObjectHelper.SkipConstructor<PartyBase>();
            party.MemberRoster = TroopRoster.CreateDummyTroopRoster();
            if (side != None) party._mapEventSide = new MapEventSide(battle, side, party);
            return party;
        }

        var result = SnareTheWealthyFinalizationProofStrategy.Classify((Choice)choice, battle, Participant(owner),
            Participant(caravan), Participant(gang), stillFighting);
        Assert.Equal((Branch)expected, result);
    }
}
