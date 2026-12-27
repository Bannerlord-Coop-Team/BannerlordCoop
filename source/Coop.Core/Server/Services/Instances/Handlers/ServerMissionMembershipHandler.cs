using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Network.Session;
using Coop.Core.Common.Session;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System.Globalization;
using System.Net;

namespace Coop.Core.Server.Services.Instances.Handlers;

/// <summary>
/// Tracks relay membership, introduces both sides with <see cref="NetworkMissionPeerEntered"/>, and fans
/// graceful or disconnected departures to the remaining mission members; a naval disconnect reaches them as a leave (D4).
/// </summary>
public class ServerMissionMembershipHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServerMissionMembershipHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IMissionManager missionManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly IBattleHostRetentionPolicy retentionPolicy;
    private readonly ISessionTunnelIdentityResolver tunnelIdentityResolver;

    public ServerMissionMembershipHandler(
        IMessageBroker messageBroker,
        IMissionManager missionManager,
        INetwork network,
        IPlayerManager playerManager,
        IBattleHostRetentionPolicy retentionPolicy)
        : this(messageBroker, missionManager, network, playerManager, retentionPolicy, null)
    {
    }

    public ServerMissionMembershipHandler(
        IMessageBroker messageBroker,
        IMissionManager missionManager,
        INetwork network,
        IPlayerManager playerManager,
        IBattleHostRetentionPolicy retentionPolicy,
        ISessionTunnelIdentityResolver tunnelIdentityResolver)
    {
        this.messageBroker = messageBroker;
        this.missionManager = missionManager;
        this.network = network;
        this.playerManager = playerManager;
        this.retentionPolicy = retentionPolicy;
        this.tunnelIdentityResolver = tunnelIdentityResolver;

        messageBroker.Subscribe<NetworkRequestMissionIntroduction>(Handle_RequestMissionIntroduction);
        messageBroker.Subscribe<NetworkMissionEntered>(Handle_MissionEntered);
        messageBroker.Subscribe<NetworkMissionLeft>(Handle_MissionLeft);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestMissionIntroduction>(Handle_RequestMissionIntroduction);
        messageBroker.Unsubscribe<NetworkMissionEntered>(Handle_MissionEntered);
        messageBroker.Unsubscribe<NetworkMissionLeft>(Handle_MissionLeft);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
    }

    private void Handle_RequestMissionIntroduction(MessagePayload<NetworkRequestMissionIntroduction> payload)
    {
        if (payload.Who is not NetPeer peer)
            return;

        var request = payload.What;
        // Keep a previous visit's queued leave ahead of the next visit's authorization.
        GameThread.RunSafe(() =>
        {
            if (playerManager.TryGetCurrentController(peer, out var controllerId) &&
                missionManager.TryAuthorizeIntroduction(peer, controllerId, request.InstanceId, request.RequestId, out var token))
            {
                network.Send(peer, new NetworkMissionIntroductionAuthorized(request.InstanceId, request.RequestId, token));
            }
        }, context: nameof(Handle_RequestMissionIntroduction));
    }

    // Admits the entrant to the instance and introduces it and the existing members to each other.
    private void Handle_MissionEntered(MessagePayload<NetworkMissionEntered> payload)
    {
        if (payload.Who is not NetPeer peer)
            return;

        var message = payload.What;
        if (!playerManager.TryGetCurrentController(peer, out var controllerId))
        {
            Logger.Debug("Ignoring mission entry for instance {Instance} from stale or unregistered peer {Peer}",
                message.InstanceId, peer);
            return;
        }

        // Sent before admission so it reaches the relay channel ahead of any relay forwarded to this peer, since forwarding
        // runs on this Poller thread. SendImmediate, because Send routes through the join queue.
        network.SendImmediate(peer, RelayPacket.EntryBarrier(message.InstanceId, message.Generation));

        GameThread.RunSafe(() =>
        {
            if (!missionManager.TryEnterMission(peer, controllerId, message.InstanceId, out var result))
            {
                // Only a concluded or finalized battle refuses an entry, so a late joiner leaves the mission it just opened.
                network.Send(peer, new NetworkEndBattleMission(message.InstanceId));
                return;
            }

            try
            {
                // This is sent first on the same ReliableOrdered campaign connection. The client does not
                // initiate or accept a mapped mission link until it has this server-issued credential.
                network.Send(peer, new NetworkMissionCredentialIssued(
                    result.InstanceId,
                    result.PeerCredential));
            }
            finally
            {
                // The member is in either way, so the battle has to hear of it even when that send fails.
                if (result.Status != MissionEntryStatus.Unchanged)
                {
                    foreach (var departure in result.PreviousDepartures)
                        PublishDeparture(departure, wasRetreat: true);

                    // A replacement peer must report battle completion again even though membership is preserved.
                    messageBroker.Publish(this, new MissionMemberEntered(
                        result.ControllerId, result.InstanceId, result.IsFirstMember, message.StartReservationId));
                }
            }

            // Introduce the entrant and each existing member to each other so both sides can rebuild their mesh.
            var newcomerSteamId = ResolveSteamId(peer, result.ControllerId);
            foreach (var (otherControllerId, otherPeer, otherPeerCredential) in result.ExistingMembers)
            {
                var existingSteamId = ResolveSteamId(otherPeer, otherControllerId);

                network.Send(otherPeer, new NetworkMissionPeerEntered(
                    result.ControllerId,
                    result.InstanceId,
                    newcomerSteamId,
                    result.PeerCredential));
                network.Send(peer, new NetworkMissionPeerEntered(
                    otherControllerId,
                    result.InstanceId,
                    existingSteamId,
                    otherPeerCredential));
            }
        }, context: nameof(Handle_MissionEntered));
    }

    private ulong ResolveSteamId(NetPeer peer, string controllerId)
    {
        var endpoint = new IPEndPoint(peer.Address, peer.Port);
        if (tunnelIdentityResolver != null
            && tunnelIdentityResolver.TryGetRemoteSteamId(endpoint, out var steamId))
            return steamId;

        // The hosting client reaches its spawned server directly over loopback, so it has no tunnel
        // endpoint to map. In Release its controller id is its Steam id; constrain that fallback to a
        // managed server's local peer so arbitrary direct-IP controller ids are never treated as Steam.
        if (ManagedServerConfig.IsManagedServer
            && IPAddress.IsLoopback(peer.Address)
            && ulong.TryParse(controllerId, NumberStyles.None, CultureInfo.InvariantCulture, out steamId))
        {
            return steamId;
        }

        return 0;
    }

    private void Handle_MissionLeft(MessagePayload<NetworkMissionLeft> payload)
    {
        if (payload.Who is not NetPeer peer)
            return;

        var message = payload.What;
        if (!playerManager.TryGetCurrentController(peer, out var controllerId))
        {
            Logger.Debug("Ignoring mission leave for instance {Instance} from stale or unregistered peer {Peer}",
                message.InstanceId, peer);
            return;
        }

        missionManager.RevokeRelay(peer);

        GameThread.RunSafe(() =>
        {
            if (!missionManager.TryLeaveMission(peer, controllerId, message.InstanceId, out var departure))
                return;

            PublishDeparture(departure, wasRetreat: true);
        }, context: nameof(Handle_MissionLeft));
    }

    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        var peer = payload.What.PlayerId;
        missionManager.RevokeRelay(peer);

        GameThread.RunSafe(() =>
        {
            var departures = missionManager.HandleDisconnect(peer);
            foreach (var departure in departures)
                PublishDeparture(departure, wasRetreat: false);
        }, context: nameof(Handle_PlayerDisconnected));
    }

    // [Game thread] Tells the remaining members and the server's own handlers that a member left. A naval disconnect goes
    // to the members as a leave (D4), but the server still sees it was no retreat, so no final health snapshot came.
    private void PublishDeparture(MissionDeparture departure, bool wasRetreat)
    {
        bool leaves = wasRetreat || retentionPolicy.DisconnectWithdraws(departure.InstanceId);
        foreach (var (_, otherPeer) in departure.RemainingMembers)
        {
            // Each on its own, so a failed send doesn't keep the other members or the server's own handlers from hearing it.
            GameThread.RunSafe(() =>
            {
                if (leaves)
                    network.Send(otherPeer, new MissionPeerLeft(departure.ControllerId, departure.InstanceId));
                else
                    network.Send(otherPeer, new MissionPeerDisconnected(departure.ControllerId, departure.InstanceId));
            }, context: $"Tell a member of {departure.InstanceId} that {departure.ControllerId} left");
        }

        messageBroker.Publish(this, new MissionMemberDeparted(
            departure.ControllerId,
            departure.InstanceId,
            wasRetreat,
            departure.IsInstanceEmpty,
            withdraws: leaves));
    }
}
