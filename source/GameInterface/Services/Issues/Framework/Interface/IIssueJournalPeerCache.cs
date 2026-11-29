using LiteNetLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Resolves the current recipient of an issue journal.</summary>
internal interface IIssueJournalPeerCache
{
    void Remember(IssueBase issue, string controllerId);
    bool TryGetRecipientForOwner(IssueBase issue, string controllerId, out NetPeer peer);
    bool TryGetAcceptingPeer(IssueBase issue, out NetPeer peer);
}
