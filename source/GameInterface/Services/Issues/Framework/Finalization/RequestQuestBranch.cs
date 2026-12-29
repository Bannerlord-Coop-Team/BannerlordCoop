using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Framework.Finalization;

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestQuestBranch : ICommand
{
    [ProtoMember(1)]
    public readonly string IssueOwnerId;

    [ProtoMember(2)]
    public readonly string IssueId;

    [ProtoMember(3)]
    public readonly byte Proof;

    [ProtoMember(4)]
    public readonly int ChoiceConversationId;

    public RequestQuestBranch(string issueOwnerId, string issueId, byte proof, int choiceConversationId = 0)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Proof = proof;
        ChoiceConversationId = choiceConversationId;
    }
}
