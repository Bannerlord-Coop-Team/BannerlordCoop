using Coop.Api.Messaging;
using ProtoBuf;
using System;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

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

/// <summary>Converts between the owner's dialogue choice and the action sent to the server.</summary>
internal static class SnareTheWealthyActionExtensions
{
    public static SnareTheWealthyAction ToAction(this Choice choice) => choice switch
    {
        Choice.SidedWithGang => SnareTheWealthyAction.SideWithGang,
        Choice.SidedWithCaravan => SnareTheWealthyAction.SideWithCaravan,
        Choice.BetrayedBoth => SnareTheWealthyAction.BetrayBoth,
        _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, null),
    };

    public static Choice ToChoice(this SnareTheWealthyAction action) => action switch
    {
        SnareTheWealthyAction.SideWithGang => Choice.SidedWithGang,
        SnareTheWealthyAction.SideWithCaravan => Choice.SidedWithCaravan,
        SnareTheWealthyAction.BetrayBoth => Choice.BetrayedBoth,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };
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
