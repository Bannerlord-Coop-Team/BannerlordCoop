using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>
/// The server's counts for the owner's quest and, after a judged tournament, what the thug tells the owner.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkBettingFraudProgress : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly int FixedTournamentCount;
    [ProtoMember(4)] public readonly int MinorOffensiveCount;
    [ProtoMember(5)] public readonly int ConversationState;

    public NetworkBettingFraudProgress(string issueOwnerId, string issueId, int fixedTournamentCount,
        int minorOffensiveCount, int conversationState)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        FixedTournamentCount = fixedTournamentCount;
        MinorOffensiveCount = minorOffensiveCount;
        ConversationState = conversationState;
    }
}
