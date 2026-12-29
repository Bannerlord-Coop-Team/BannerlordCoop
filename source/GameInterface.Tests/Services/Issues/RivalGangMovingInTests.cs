using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using HarmonyLib;
using ProtoBuf;
using System.IO;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using Xunit;
using Branch = GameInterface.Services.Issues.Quests.RivalGangMovingIn.RivalGangMovingInBranch;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks what survives a different local clock and the two directions of the fight handshake.</summary>
public class RivalGangMovingInTests
{
    [Fact]
    public void AcceptReplacesBothConstructorDeadlinesAndTheJournalDueTime()
    {
        var source = WithDeadlines(12345678901, 67890123456);
        var server = WithDeadlines(12345670000, 67890120000);
        var strategy = new RivalGangMovingInQuestSolutionAcceptStrategy();

        strategy.Apply(server, strategy.Capture(source));

        var quest = (Quest)server.IssueQuest;
        Assert.Equal(12345678901, quest._preparationCompletionTime.NumTicks);
        Assert.Equal(67890123456, quest._questTimeoutTime.NumTicks);
        Assert.Equal(67890123456, quest.QuestDueTime.NumTicks);
    }

    [Fact]
    public void FightNoticeKeepsTheTwoHenchmenAndTheirPartiesDistinct()
    {
        var sent = new NetworkRivalGangBattle("giver", "generation", RivalGangNotice.Fight,
            "rival-party", "ally-party", "rival-hero", "ally-hero");

        var received = RoundTrip(sent);

        Assert.Equal("giver", received.IssueOwnerId);
        Assert.Equal("generation", received.IssueId);
        Assert.Equal((byte)RivalGangNotice.Fight, received.Notice);
        Assert.Equal("rival-party", received.RivalPartyId);
        Assert.Equal("ally-party", received.AllyPartyId);
        Assert.Equal("rival-hero", received.RivalHenchmanId);
        Assert.Equal("ally-hero", received.AllyHenchmanId);
    }

    [Theory]
    [InlineData((byte)Branch.LoyalVictory, true, false)]
    [InlineData((byte)Branch.LoyalDefeat, false, false)]
    [InlineData((byte)Branch.BetrayalVictory, true, true)]
    [InlineData((byte)Branch.BetrayalDefeat, false, true)]
    public void ServerReadsTheOwnersResultAndSideFromTheSameRequest(byte proof, bool won, bool betrayed)
    {
        var received = RoundTrip(new RequestQuestBranch("giver", "generation", proof));

        var result = RivalGangMovingInFinalizationProofStrategy.FightResult((Branch)received.Proof);

        Assert.Equal("generation", received.IssueId);
        Assert.True(result.HasValue);
        Assert.Equal((won, betrayed), result.Value);
    }

    private static Issue WithDeadlines(long preparation, long timeout)
    {
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        AccessTools.Field(typeof(Quest), nameof(Quest._preparationCompletionTime)).SetValue(quest, new CampaignTime(preparation));
        AccessTools.Field(typeof(Quest), nameof(Quest._questTimeoutTime)).SetValue(quest, new CampaignTime(timeout));
        quest.QuestDueTime = new CampaignTime(timeout);
        var issue = (Issue)RuntimeHelpers.GetUninitializedObject(typeof(Issue));
        issue.IssueQuest = quest;
        return issue;
    }

    private static T RoundTrip<T>(T message)
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, message);
        stream.Position = 0;
        return Serializer.Deserialize<T>(stream);
    }
}
