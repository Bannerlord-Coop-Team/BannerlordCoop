using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>
/// The owner pressed done on the gang leader's hand-in screen. The party screen commit that follows it carries the
/// troops that left the owner's party.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestGangRecruitsHandIn : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;

    public RequestGangRecruitsHandIn(string issueOwnerId, string issueId)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
    }
}
