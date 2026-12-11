using LiteNetLib;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Resolves the current recipient of an issue journal.</summary>
internal interface IIssueJournalPeerCache
{
    void Remember(IssueBase issue, string controllerId);
    /// <summary>Finds the current owner's peer or the still-registered accepting peer.</summary>
    bool TryGetRecipient(IssueBase issue, string giverId, out NetPeer peer);
}
