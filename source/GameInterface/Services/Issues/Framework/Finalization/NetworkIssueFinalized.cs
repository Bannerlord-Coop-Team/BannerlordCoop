using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Framework.Finalization;

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkIssueFinalized : ICommand
{
    [ProtoMember(1)]
    public readonly string IssueOwnerId;

    [ProtoMember(2)]
    public readonly string IssueId;

    [ProtoMember(3)]
    public readonly IssueOutcome Outcome;

    [ProtoMember(4)]
    public readonly int ChoiceConversationId;

    public NetworkIssueFinalized(string issueOwnerId, string issueId, IssueOutcome outcome, int choiceConversationId = 0)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Outcome = outcome;
        ChoiceConversationId = choiceConversationId;
    }
}
