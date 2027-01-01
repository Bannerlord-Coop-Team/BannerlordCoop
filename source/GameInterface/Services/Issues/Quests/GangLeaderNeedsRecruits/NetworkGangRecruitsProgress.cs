using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>The server's delivered recruit count and reward, sent to the quest's owner.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkGangRecruitsProgress : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly int Delivered;
    [ProtoMember(4)] public readonly int RewardGold;
    [ProtoMember(5)] public readonly bool ReachedRequestedAmount;

    public NetworkGangRecruitsProgress(string issueOwnerId, string issueId, int delivered, int rewardGold,
        bool reachedRequestedAmount)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Delivered = delivered;
        RewardGold = rewardGold;
        ReachedRequestedAmount = reachedRequestedAmount;
    }
}
