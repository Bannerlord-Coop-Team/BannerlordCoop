using GameInterface.Services.Kingdoms;
using GameInterface.Services.Kingdoms.Data;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.Kingdoms;

public class KingdomDecisionRoundPresentationTests
{
    private readonly KingdomDecisionRoundPresentation presentation = new();

    [Theory]
    [InlineData("Vote for the new owner of Danustica", 54, "Vote for the new owner of Danustica. (Voting ends in 54s)")]
    [InlineData("Vote for the new owner of Danustica.", 54, "Vote for the new owner of Danustica. (Voting ends in 54s)")]
    [InlineData("", 54, "Voting ends in 54s")]
    [InlineData("Vote for the new owner of Danustica", null, "Vote for the new owner of Danustica")]
    public void FormatTitle_AppendsCountdownToBaseTitle(string baseTitle, int? remainingSeconds, string expected)
    {
        Assert.Equal(expected, presentation.FormatTitle(baseTitle, remainingSeconds));
    }

    [Theory]
    [InlineData("Alice", "alice", true, "Alice")]
    [InlineData("Alice", "alice", false, "Alice (disconnected)")]
    public void FormatWaitingClan_LabelsByClanAndConnection(string players, string clan, bool connected, string expected)
    {
        var status = new KingdomDecisionRoundClanStatusData("clan_a", clan, players, false, connected);

        Assert.Equal(expected, KingdomDecisionRoundPresentation.FormatWaitingClan(status));
    }

    [Fact]
    public void FormatWaitingFeedback_PrefixesSubmittedStatusAndSplitsNamesIntoFourColumns()
    {
        var waitingClans = new[]
        {
            new KingdomDecisionRoundClanStatusData("clan_a", "Clan A", "Alice", false, true),
            new KingdomDecisionRoundClanStatusData("clan_b", "Clan B", "Bob", false, false),
            new KingdomDecisionRoundClanStatusData("clan_c", "Clan C", "Cara", false, true),
            new KingdomDecisionRoundClanStatusData("clan_d", "Clan D", "Cara", false, true),
            new KingdomDecisionRoundClanStatusData("clan_e", "Clan E", "Eve", false, true),
        };

        KingdomDecisionWaitingFeedback feedback = presentation.FormatWaitingFeedback(true, waitingClans);

        Assert.Equal("Vote submitted. Waiting for remaining players:", feedback.Header);
        Assert.Equal(4, feedback.Columns.Count);
        Assert.Equal("Alice (Clan A)\nBob (Clan B, disconnected)", feedback.Columns[0]);
        Assert.Equal("Cara (Clan C)\nCara (Clan D)", feedback.Columns[1]);
        Assert.Equal("Eve (Clan E)", feedback.Columns[2]);
        Assert.Equal(string.Empty, feedback.Columns[3]);
        Assert.Equal(5, feedback.Columns.Sum(column => string.IsNullOrEmpty(column) ? 0 : column.Split('\n').Length));
    }
}
