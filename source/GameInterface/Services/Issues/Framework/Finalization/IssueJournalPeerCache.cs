using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Finalization;

/// <summary>Retains each accepting peer for the lifetime of its issue.</summary>
internal sealed class IssueJournalPeerCache : IIssueJournalPeerCache
{
    private readonly IPlayerManager players;
    private readonly ConditionalWeakTable<IssueBase, AcceptedRecipient> recipients = new();
    private readonly object sync = new();

    public IssueJournalPeerCache(IPlayerManager players)
    {
        this.players = players;
    }

    public void Remember(IssueBase issue, string controllerId)
    {
        var recipient = players.TryGetPlayer(controllerId, out var player) && players.TryGetPeer(controllerId, out var peer)
            ? new AcceptedRecipient(player, peer)
            : null;
        lock (sync)
        {
            recipients.Remove(issue);
            if (recipient != null) recipients.Add(issue, recipient);
        }
    }

    public bool TryGetPeer(IssueBase issue, string ownerControllerId, out NetPeer peer)
    {
        if (ownerControllerId != null && players.TryGetPeer(ownerControllerId, out peer))
            return peer.ConnectionState == ConnectionState.Connected;

        AcceptedRecipient accepted;
        lock (sync)
        {
            if (!recipients.TryGetValue(issue, out accepted))
            {
                peer = null;
                return false;
            }
        }

        peer = accepted.Peer;
        if (peer.ConnectionState != ConnectionState.Connected) return false;

        // Game over can remove the registration while keeping the connection open for character creation.
        return players.TryGetCurrentController(peer, out var controllerId) &&
               players.TryGetPlayer(controllerId, out var current) &&
               ReferenceEquals(current, accepted.Player);
    }

    /// <summary>Identifies the exact registration and peer that accepted the issue.</summary>
    private sealed class AcceptedRecipient
    {
        public Player Player { get; }
        public NetPeer Peer { get; }

        public AcceptedRecipient(Player player, NetPeer peer)
        {
            Player = player;
            Peer = peer;
        }
    }
}
