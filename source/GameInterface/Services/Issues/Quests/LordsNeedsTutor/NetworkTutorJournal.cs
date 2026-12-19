using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Finalization;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkTutorJournal : ICommand
{
    [ProtoMember(1)] public readonly string GiverId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly bool FirstConversation;
    [ProtoMember(4)] public readonly bool Ready;
    [ProtoMember(5)] public readonly bool Failed;
    [ProtoMember(6)] public readonly IssueJournalEntry[] Entries;

    public NetworkTutorJournal(string giverId, string issueId, bool firstConversation, bool ready, bool failed,
        IssueJournalEntry[] entries)
    {
        GiverId = giverId;
        IssueId = issueId;
        FirstConversation = firstConversation;
        Ready = ready;
        Failed = failed;
        Entries = entries;
    }
}
