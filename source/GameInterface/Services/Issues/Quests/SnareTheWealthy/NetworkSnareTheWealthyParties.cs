using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Finalization;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Binds both server parties and the merchant log on the owner only.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkSnareTheWealthyParties : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly string CaravanId;
    [ProtoMember(4)] public readonly string GangId;
    [ProtoMember(5)] public readonly IssueJournalEntry[] Journal;

    public NetworkSnareTheWealthyParties(string issueOwnerId, string issueId, string caravanId, string gangId,
        IssueJournalEntry[] journal)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        CaravanId = caravanId;
        GangId = gangId;
        Journal = journal;
    }
}
