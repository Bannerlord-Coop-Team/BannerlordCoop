using Coop.Api.Messaging;
using GameInterface.Services.TroopRosters.Data;
using Helpers;
using LiteNetLib;

namespace GameInterface.Services.Party.Messages;

public readonly struct PartyDoneLogicApplied : IEvent
{
    public NetPeer Requester { get; }
    public PartyScreenHelper.PartyScreenMode Mode { get; }
    public TroopRosterData MemberDelta { get; }
    public string MainHeroId { get; }
    // Filled by IAlternativeSolutionPicker when the commit sends troops for an issue
    public string IssueOwnerId { get; }
    public string IssueId { get; }
    // Filled by IPartyCommitHandIn when the commit hands troops in for a quest
    public string HandInIssueOwnerId { get; }
    public string HandInIssueId { get; }

    public PartyDoneLogicApplied(NetPeer requester, PartyScreenHelper.PartyScreenMode mode, TroopRosterData memberDelta,
        string mainHeroId = null, string issueOwnerId = null, string issueId = null, string handInIssueOwnerId = null,
        string handInIssueId = null)
    {
        Requester = requester;
        Mode = mode;
        MemberDelta = memberDelta;
        MainHeroId = mainHeroId;
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        HandInIssueOwnerId = handInIssueOwnerId;
        HandInIssueId = handInIssueId;
    }
}
