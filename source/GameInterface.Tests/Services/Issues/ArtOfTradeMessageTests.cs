using GameInterface.Services.Issues.Quests.ArtOfTrade;
using ProtoBuf;
using System.IO;
using Xunit;

namespace GameInterface.Tests.Services.Issues;

public class ArtOfTradeMessageTests
{
    [Fact]
    public void ProgressRetainsTheIssueIdentityAndSaleTotals()
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, new RequestArtOfTradeProgress("giver", "issue_7", 9, 120, 1));
        stream.Position = 0;
        var copy = Serializer.Deserialize<RequestArtOfTradeProgress>(stream);

        Assert.Equal("giver", copy.IssueOwnerId);
        Assert.Equal("issue_7", copy.IssueId);
        Assert.Equal(9, copy.SoldCount);
        Assert.Equal(120, copy.GatheredDenars);
        Assert.Equal(1, copy.DaysPassed);
    }
}
