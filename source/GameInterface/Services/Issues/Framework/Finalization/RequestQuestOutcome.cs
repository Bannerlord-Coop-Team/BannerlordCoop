using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.Localization;

namespace GameInterface.Services.Issues.Framework.Finalization;

[ProtoContract(SkipConstructor = true)]
public readonly struct RequestQuestOutcome : ICommand
{
    [ProtoMember(1)]
    public readonly string IssueOwnerId;

    [ProtoMember(2)]
    public readonly string IssueId;

    [ProtoMember(3)]
    public readonly IssueOutcome Outcome;

    [ProtoMember(4)]
    public readonly TextObject Log;

    [ProtoMember(5)]
    public readonly int ChoiceConversationId;

    public RequestQuestOutcome(string issueOwnerId, string issueId, IssueOutcome outcome,
        TextObject log = null, int choiceConversationId = 0)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Outcome = outcome;
        Log = log;
        ChoiceConversationId = choiceConversationId;
    }
}
