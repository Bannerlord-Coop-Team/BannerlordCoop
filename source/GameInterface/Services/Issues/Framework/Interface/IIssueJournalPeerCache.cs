using LiteNetLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Finds the owner of an issue journal after vanilla drops the issue's ownership.</summary>
internal interface IIssueJournalPeerCache
{
    void Remember(IssueBase issue, string controllerId);
    bool TryGetPeer(IssueBase issue, string ownerControllerId, out NetPeer peer);
}
