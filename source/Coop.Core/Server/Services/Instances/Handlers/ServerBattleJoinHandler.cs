using Common;
using Common.Logging;
using Common.Network.Messages;
using Coop.Api.Messaging;
using Coop.Core.Server.Services.Instances.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;

namespace Coop.Core.Server.Services.Instances.Handlers;

/// <summary>[Server] Keeps track of the players who joined a battle and haven't entered its mission yet. The mission holds
/// the battle until nobody is in it or loading into it (BR-003, BR-017).</summary>
public class ServerBattleJoinHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServerBattleJoinHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IMissionManager missionManager;
    private readonly IBattleJoinLedger joinLedger;
    private readonly IBattleMissionClaim missionClaim;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;

    internal TimeSpan JoinReservationTimeout { get; set; } = TimeSpan.FromMinutes(2);

    public ServerBattleJoinHandler(
        IMessageBroker messageBroker,
        IMissionManager missionManager,
        IBattleJoinLedger joinLedger,
        IBattleMissionClaim missionClaim,
        IObjectManager objectManager,
        IPlayerManager playerManager)
    {
        this.messageBroker = messageBroker;
        this.missionManager = missionManager;
        this.joinLedger = joinLedger;
        this.missionClaim = missionClaim;
        this.objectManager = objectManager;
        this.playerManager = playerManager;

        messageBroker.Subscribe<BattleJoinAccepted>(Handle_BattleJoinAccepted);
        messageBroker.Subscribe<BattleJoinCancelled>(Handle_BattleJoinCancelled);
        messageBroker.Subscribe<NetworkBattleOpenRefused>(Handle_NetworkBattleOpenRefused);
        messageBroker.Subscribe<MissionMemberEntered>(Handle_MissionMemberEntered);
        messageBroker.Subscribe<MissionMemberDeparted>(Handle_MissionMemberDeparted);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<BattleJoinAccepted>(Handle_BattleJoinAccepted);
        messageBroker.Unsubscribe<BattleJoinCancelled>(Handle_BattleJoinCancelled);
        messageBroker.Unsubscribe<NetworkBattleOpenRefused>(Handle_NetworkBattleOpenRefused);
        messageBroker.Unsubscribe<MissionMemberEntered>(Handle_MissionMemberEntered);
        messageBroker.Unsubscribe<MissionMemberDeparted>(Handle_MissionMemberDeparted);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
    }

    private void Handle_BattleJoinAccepted(MessagePayload<BattleJoinAccepted> payload)
    {
        var reservation = payload.What;
        RunSerialized(() =>
        {
            // A start counts for a player in the mission too: it can reach them right after they left and send them back in.
            if (!reservation.EntersMission &&
                missionManager.TryGetControllers(reservation.InstanceId, out var members) &&
                members.Contains(reservation.ControllerId))
            {
                return;
            }

            joinLedger.AddJoin(new PendingJoin(
                reservation.InstanceId,
                reservation.ControllerId,
                reservation.ReservationId,
                reservation.Peer,
                DateTime.UtcNow + JoinReservationTimeout,
                reservation.EntersMission));
        });
    }

    private void Handle_BattleJoinCancelled(MessagePayload<BattleJoinCancelled> payload)
    {
        var cancellation = payload.What;
        RunSerialized(() =>
        {
            joinLedger.RemoveJoins(cancellation.InstanceId, cancellation.ControllerId, cancellation.ReservationId);
            EndJoins(cancellation.InstanceId);
        });
    }

    // A client that opened no mission for a start will not enter from it, so that join no longer holds the claim or the
    // conclusion (BR-017).
    private void Handle_NetworkBattleOpenRefused(MessagePayload<NetworkBattleOpenRefused> payload)
    {
        var mapEventId = payload.What.MapEventId;
        if (payload.Who is not NetPeer peer || !playerManager.TryGetCurrentController(peer, out var controllerId))
        {
            Logger.Warning("Ignoring refused battle mission open for {Instance}: sender is not a current player", mapEventId);
            return;
        }

        RunSerialized(() =>
        {
            int released = joinLedger.RemoveRefusedJoins(mapEventId, controllerId, peer, payload.What.ReservationId);
            if (released == 0)
            {
                // The reservation already expired or the player entered, so there is nothing left to release.
                Logger.Information("Refused battle mission open from {Controller} for {Instance} had no pending join to release",
                    controllerId, mapEventId);
                return;
            }

            Logger.Information("Released {Count} pending join(s) for {Controller} in {Instance}: the client opened no mission",
                released, controllerId, mapEventId);
            EndJoins(mapEventId);
        });
    }

    // The battle doesn't end here: it waits for the entrant's own result. The completion handler hears of the entry too, in
    // either order, because it only resets the entrant's report and deadline and neither handler rechecks the battle.
    private void Handle_MissionMemberEntered(MessagePayload<MissionMemberEntered> payload)
    {
        var entry = payload.What;
        // In calls of their own, so an error in either doesn't stop the other.
        RunSerialized(() => joinLedger.RemoveEnteredJoins(entry.InstanceId, entry.ControllerId, entry.StartReservationId));
        RunSerialized(() => ClaimMissionForEntrant(entry));
    }

    // A player who gets in after their join ran out finds the battle given back (BR-003).
    private void ClaimMissionForEntrant(MissionMemberEntered entry)
    {
        // Towns and tournaments are instances too, but have no battle to claim.
        if (!objectManager.TryGetObject<MapEvent>(entry.InstanceId, out _))
            return;

        if (!missionClaim.TryClaimForEntrant(entry.InstanceId))
        {
            Logger.Warning("{Controller} entered the mission of battle {MapEventId} while a player simulation resolves it",
                entry.ControllerId, entry.InstanceId);
        }
    }

    private void Handle_MissionMemberDeparted(MessagePayload<MissionMemberDeparted> payload)
    {
        var departure = payload.What;
        // Leaving answers no start that is still on its way to the player.
        RunSerialized(() => EndJoins(departure.InstanceId, departure.ControllerId));
    }

    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        var peer = payload.What.PlayerId;
        RunSerialized(() =>
        {
            foreach (var instanceId in joinLedger.RemoveJoinsOf(peer).Select(join => join.InstanceId).Distinct())
                EndJoins(instanceId);
        });
    }

    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload)
    {
        RunSerialized(() =>
        {
            var expired = joinLedger.RemoveExpiredJoins(DateTime.UtcNow);
            foreach (var join in expired)
            {
                Logger.Warning("Battle join reservation for {Controller} in {Instance} expired after {Timeout}",
                    join.ControllerId, join.InstanceId, JoinReservationTimeout);
            }

            foreach (var instanceId in expired.Select(join => join.InstanceId).Distinct())
                EndJoins(instanceId);
        });
    }

    // Gives the battle back in a call of its own, because an error there must not keep the battle from ending.
    private void EndJoins(string instanceId, string departedControllerId = null)
    {
        RunSerialized(() => ReleaseVacatedMission(instanceId));
        messageBroker.Publish(this, new BattleJoinsEnded(instanceId, departedControllerId));
    }

    // The claim doesn't wait for a player who only joined the battle, but the conclusion does.
    private void ReleaseVacatedMission(string instanceId)
    {
        if (!missionManager.TryGetControllers(instanceId, out _) && !joinLedger.IsAnyoneLoading(instanceId))
            missionClaim.Release(instanceId);
    }

    // Keeps membership signals and joins on the queue the completion handler uses too.
    private static void RunSerialized(Action action, [CallerMemberName] string context = null)
        => GameThread.RunSafe(action, context: context);
}
