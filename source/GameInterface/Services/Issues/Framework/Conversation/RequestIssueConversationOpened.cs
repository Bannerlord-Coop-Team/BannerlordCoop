using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Framework.Conversation;

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestIssueConversationOpened : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;

    public RequestIssueConversationOpened(string issueOwnerId)
    {
        IssueOwnerId = issueOwnerId;
    }
}
