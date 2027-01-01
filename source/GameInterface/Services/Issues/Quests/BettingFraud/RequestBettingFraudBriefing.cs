using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// The owner was briefed by the thug and is joining a tournament: the directive the thug rolled, and the counter offer
/// notable and answer when there was one, and the tournaments the owner was already in, which are never judged.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestBettingFraudBriefing : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly int Directive;
    [ProtoMember(4)] public readonly string CounterOfferNotableId;
    [ProtoMember(5)] public readonly bool CounterOfferAccepted;
    [ProtoMember(6)] public readonly string[] JoinedSessionIds;

    public RequestBettingFraudBriefing(string issueOwnerId, string issueId, int directive,
        string counterOfferNotableId, bool counterOfferAccepted, string[] joinedSessionIds)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Directive = directive;
        CounterOfferNotableId = counterOfferNotableId;
        CounterOfferAccepted = counterOfferAccepted;
        JoinedSessionIds = joinedSessionIds;
    }
}
