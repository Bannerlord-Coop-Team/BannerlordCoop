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
    private readonly IIssueOwnershipRegistry ownership;
    private readonly ConditionalWeakTable<IssueBase, AcceptedRecipient> recipients = new();
    private readonly object sync = new();

    public IssueJournalPeerCache(IPlayerManager players, IIssueOwnershipRegistry ownership)
    {
        this.players = players;
        this.ownership = ownership;
    }

    public void Remember(IssueBase issue, string controllerId)
    {
        if (!players.TryGetPlayer(controllerId, out var player) || !players.TryGetPeer(controllerId, out var peer))
        {
            lock (sync) recipients.Remove(issue);
            return;
        }

        lock (sync)
        {
            recipients.Remove(issue);
            recipients.Add(issue, new AcceptedRecipient(player, peer));
        }
    }

    public bool TryGetRecipient(IssueBase issue, string giverId, out NetPeer peer)
    {
        if (ownership.TryGetOwner(giverId, issue.StringId, out var controllerId) &&
            players.TryGetPeer(controllerId, out var ownerPeer))
        {
            // An owner entry sends the journal to that owner's current peer only, never to the accepting peer it may have replaced
            if (ownerPeer.ConnectionState != ConnectionState.Connected)
            {
                peer = null;
                return false;
            }

            peer = ownerPeer;
            return true;
        }

        return TryGetAcceptingPeer(issue, out peer);
    }

    private bool TryGetAcceptingPeer(IssueBase issue, out NetPeer peer)
    {
        peer = null;
        AcceptedRecipient accepted;
        lock (sync)
        {
            if (!recipients.TryGetValue(issue, out accepted)) return false;
        }
        if (accepted.Peer.ConnectionState != ConnectionState.Connected) return false;

        // Game over can remove the registration while keeping the connection open for character creation.
        var isAcceptingRegistration = players.TryGetCurrentController(accepted.Peer, out var controllerId) &&
            players.TryGetPlayer(controllerId, out var current) && ReferenceEquals(current, accepted.Player);
        if (!isAcceptingRegistration) return false;

        peer = accepted.Peer;
        return true;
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
