using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;

/// <summary>The next screen for the owner after the server handles the request.</summary>
internal enum RivalGangNotice : byte
{
    Refused,
    Fight,
    HandIn,
}

/// <summary>Sent only to the owner, after the parties, henchmen and battle have replicated.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkRivalGangBattle : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly byte Notice;
    [ProtoMember(4)] public readonly string RivalPartyId;
    [ProtoMember(5)] public readonly string AllyPartyId;
    [ProtoMember(6)] public readonly string RivalHenchmanId;
    [ProtoMember(7)] public readonly string AllyHenchmanId;

    internal NetworkRivalGangBattle(string issueOwnerId, string issueId, RivalGangNotice notice,
        string rivalPartyId = null, string allyPartyId = null, string rivalHenchmanId = null, string allyHenchmanId = null)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Notice = (byte)notice;
        RivalPartyId = rivalPartyId;
        AllyPartyId = allyPartyId;
        RivalHenchmanId = rivalHenchmanId;
        AllyHenchmanId = allyHenchmanId;
    }
}
