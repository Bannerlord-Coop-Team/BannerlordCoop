using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// The owner told the hideout leader they pay for the stolen goods, or take them by force.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestGangLeaderDeal : ICommand
{
    [ProtoMember(1)]
    public readonly string IssueOwnerId;

    [ProtoMember(2)]
    public readonly string IssueId;

    [ProtoMember(3)]
    public readonly GangLeaderDeal Deal;

    public RequestGangLeaderDeal(string issueOwnerId, string issueId, GangLeaderDeal deal)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Deal = deal;
    }
}
