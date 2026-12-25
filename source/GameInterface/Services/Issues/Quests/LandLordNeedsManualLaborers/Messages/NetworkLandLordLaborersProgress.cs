using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Messages;

/// <summary>The server's count of delivered prisoners and the headman's offer, sent to the quest's owner.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkLandLordLaborersProgress : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly int Delivered;
    [ProtoMember(4)] public readonly int RewardGold;
    [ProtoMember(5)] public readonly bool ReachedMaximum;
    [ProtoMember(6)] public readonly bool CounterOfferGiven;
    [ProtoMember(7)] public readonly bool ShareProfit;

    public NetworkLandLordLaborersProgress(string issueOwnerId, string issueId, int delivered, int rewardGold,
        bool reachedMaximum, bool counterOfferGiven, bool shareProfit)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Delivered = delivered;
        RewardGold = rewardGold;
        ReachedMaximum = reachedMaximum;
        CounterOfferGiven = counterOfferGiven;
        ShareProfit = shareProfit;
    }
}
