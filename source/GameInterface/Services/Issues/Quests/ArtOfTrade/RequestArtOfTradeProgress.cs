using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

/// <summary>The owner's sale totals, sent before a choice so the server settles it with them.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestArtOfTradeProgress : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly int SoldCount;
    [ProtoMember(4)] public readonly int GatheredDenars;
    [ProtoMember(5)] public readonly int DaysPassed;

    public RequestArtOfTradeProgress(string issueOwnerId, string issueId, int soldCount, int gatheredDenars, int daysPassed)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        SoldCount = soldCount;
        GatheredDenars = gatheredDenars;
        DaysPassed = daysPassed;
    }
}
