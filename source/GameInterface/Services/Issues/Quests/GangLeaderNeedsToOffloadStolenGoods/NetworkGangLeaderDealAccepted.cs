using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// The server took the owner's payment, or recorded the fight, for the stolen goods.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkGangLeaderDealAccepted : ICommand
{
    [ProtoMember(1)]
    public readonly string IssueOwnerId;

    [ProtoMember(2)]
    public readonly string IssueId;

    [ProtoMember(3)]
    public readonly GangLeaderDeal Deal;

    public NetworkGangLeaderDealAccepted(string issueOwnerId, string issueId, GangLeaderDeal deal)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Deal = deal;
    }
}
