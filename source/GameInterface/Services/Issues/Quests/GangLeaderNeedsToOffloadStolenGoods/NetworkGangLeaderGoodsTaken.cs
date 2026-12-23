using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// The owner won the fight at the quest's hideout and now carries the stolen goods.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkGangLeaderGoodsTaken : ICommand
{
    [ProtoMember(1)]
    public readonly string IssueOwnerId;

    [ProtoMember(2)]
    public readonly string IssueId;

    public NetworkGangLeaderGoodsTaken(string issueOwnerId, string issueId)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
    }
}
