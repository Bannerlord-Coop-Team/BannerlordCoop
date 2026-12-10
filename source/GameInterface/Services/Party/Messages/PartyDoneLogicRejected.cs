using Common.Messaging;
using LiteNetLib;

namespace GameInterface.Services.Party.Messages;

/// <summary>
/// The server refused a player's party screen commit, for example because their party changed since the screen opened
/// or a prisoner action or donation no longer checks out. Every refused commit publishes exactly one of these.
/// </summary>
public readonly struct PartyDoneLogicRejected : IEvent
{
    public NetPeer Requester { get; }
    public string HandInIssueOwnerId { get; }
    public string HandInIssueId { get; }

    public PartyDoneLogicRejected(NetPeer requester, string handInIssueOwnerId = null, string handInIssueId = null)
    {
        Requester = requester;
        HandInIssueOwnerId = handInIssueOwnerId;
        HandInIssueId = handInIssueId;
    }
}
