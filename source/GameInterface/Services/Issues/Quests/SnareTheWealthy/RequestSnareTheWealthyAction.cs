using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Steps of the owner's conversations that change the server's parties.</summary>
public enum SnareTheWealthyAction : byte
{
    HireEscort = 1,
    VisitAlone,
    MeetGang,
    SideWithGang,
    SideWithCaravan,
    BetrayBoth,
}

/// <summary>Identifies the issue as well as the giver so a late reply cannot advance a later quest.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestSnareTheWealthyAction : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly SnareTheWealthyAction Action;

    public RequestSnareTheWealthyAction(string issueOwnerId, string issueId, SnareTheWealthyAction action)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Action = action;
    }
}
