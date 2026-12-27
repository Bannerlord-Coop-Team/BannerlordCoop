using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Handlers;

internal class MapEventHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<MapEventHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IBattleHostRegistry hostRegistry;
    private readonly IPlayerManager playerManager;
    private readonly IBattleConcluder battleConcluder;

    public MapEventHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager,
        IMapEventLogger mapEventLogger, IBattleHostRegistry hostRegistry, IPlayerManager playerManager,
        IBattleConcluder battleConcluder)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.mapEventLogger = mapEventLogger;
        this.hostRegistry = hostRegistry;
        this.playerManager = playerManager;
        this.battleConcluder = battleConcluder;

        messageBroker.Subscribe<MapEventBattleStateChangeAttempted>(Handle_MapEventBattleStateChangeAttempted);
        messageBroker.Subscribe<NetworkChangeBattleState>(Handle_NetworkChangeBattleState);
        messageBroker.Subscribe<AuthoritativeBattleConclusionRequested>(Handle_AuthoritativeBattleConclusionRequested);

        messageBroker.Subscribe<MapEventSurrenderAttempted>(Handle_MapEventSurrenderAttempted);
        messageBroker.Subscribe<NetworkMapEventSurrender>(Handle_NetworkMapEventSurrender);
    }

    public void Dispose()
    {

        messageBroker.Unsubscribe<MapEventBattleStateChangeAttempted>(Handle_MapEventBattleStateChangeAttempted);
        messageBroker.Unsubscribe<NetworkChangeBattleState>(Handle_NetworkChangeBattleState);
        messageBroker.Unsubscribe<AuthoritativeBattleConclusionRequested>(Handle_AuthoritativeBattleConclusionRequested);

        messageBroker.Unsubscribe<MapEventSurrenderAttempted>(Handle_MapEventSurrenderAttempted);
        messageBroker.Unsubscribe<NetworkMapEventSurrender>(Handle_NetworkMapEventSurrender);
    }

    private void Handle_MapEventBattleStateChangeAttempted(MessagePayload<MapEventBattleStateChangeAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId))
            return;

        mapEventLogger.DebugMapEventId(mapEventId,
            "Sending network battle state change. BattleState={BattleState}",
            payload.What.BattleState);

        // BR-102: a battle-state report exercises host authority, so stamp it with our current host epoch
        // for this battle. Battles without a host assignment (no coop mission) send 0 = unstamped.
        int hostEpoch = hostRegistry.CurrentEpochOrZero(mapEventId);

        var message = new NetworkChangeBattleState(mapEventId, payload.What.BattleState, hostEpoch);
        network.SendAll(message);
    }

    private void Handle_NetworkChangeBattleState(MessagePayload<NetworkChangeBattleState> payload)
    {
        var report = payload.What;
        var sender = payload.Who as NetPeer;
        GameThread.Run(() =>
        {
            bool isRefused;
            try
            {
                // Every report on a battle that already has its result gets the same answer, so the sender only counts before.
                isRefused = objectManager.TryGetObject<MapEvent>(report.MapEventId, out var mapEvent) &&
                    mapEvent.BattleState == BattleState.None &&
                    !CanReport(report.MapEventId, report.BattleState, sender);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to check battle state {BattleState} for {MapEventId}", report.BattleState, report.MapEventId);
                isRefused = true;
            }

            if (isRefused)
            {
                messageBroker.Publish(this, new BattleStateChangeProcessed(report.MapEventId, report.BattleState, applied: false));
                return;
            }

            battleConcluder.TryConclude(report.MapEventId, report.BattleState, report.HostEpoch);
        });
    }

    private void Handle_AuthoritativeBattleConclusionRequested(
        MessagePayload<AuthoritativeBattleConclusionRequested> payload)
    {
        if (ModInformation.IsClient)
            return;

        var request = payload.What;
        GameThread.Run(() => battleConcluder.TryConclude(request.MapEventId, request.BattleState, request.HostEpoch));
    }

    // Only the elected battle host's conclusion is authoritative: a non-host's local mission can
    // conclude a victory the shared battle never reached (its enemies arrive as another client's
    // puppets). Applying it would run the full capture/finalize on a battle still being fought.
    private bool CanReport(string mapEventId, BattleState battleState, NetPeer sender)
    {
        if (battleState != BattleState.AttackerVictory && battleState != BattleState.DefenderVictory) return true;
        if (!hostRegistry.TryGet(mapEventId, out var hostAssignment)) return true;

        if (sender == null)
        {
            Logger.Information("Refused battle state {BattleState} for {MapEventId}: sender was not a network peer (expected host {HostControllerId})",
                battleState, mapEventId, hostAssignment.HostControllerId);
            return false;
        }

        if (!playerManager.TryGetPlayer(sender, out var sendingPlayer))
        {
            Logger.Information("Refused battle state {BattleState} for {MapEventId}: sender was not a registered player (expected host {HostControllerId})",
                battleState, mapEventId, hostAssignment.HostControllerId);
            return false;
        }

        if (sendingPlayer.ControllerId != hostAssignment.HostControllerId)
        {
            Logger.Information("Refused battle state {BattleState} for {MapEventId} from non-host {ControllerId}",
                battleState, mapEventId, sendingPlayer.ControllerId);
            return false;
        }

        return true;
    }

    private void Handle_MapEventSurrenderAttempted(MessagePayload<MapEventSurrenderAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId))
            return;

        int epoch = hostRegistry.CurrentEpochOrZero(mapEventId);
        network.SendAll(new NetworkMapEventSurrender(mapEventId, payload.What.Side, epoch));
    }

    private void Handle_NetworkMapEventSurrender(MessagePayload<NetworkMapEventSurrender> payload)
    {
        if (ModInformation.IsClient)
            return;

        var mapEventId = payload.What.MapEventId;
        var side = payload.What.Side;

        // Apply the surrender on the game thread with patches live, ahead of the battle-state relay
        // that follows on the same FIFO queue (the client forwards the surrender before it forwards
        // the resulting battle-state change). DoSurrender marks the defeated side as surrendered and
        // sets the victory state, so the server's capture takes the full surrendered prisoner count
        // instead of the reduced battle rate; the later battle-state relay then applies as a no-op.
        GameThread.Run(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging<MapEvent>(mapEventId, out var mapEvent))
                    return;

                if (mapEvent.IsHideoutBattle &&
                    (ServerBattleModeArbiter.IsMissionClaimed(mapEventId) || payload.What.HostEpoch > 0))
                {
                    if (side != BattleSideEnum.Defender || mapEvent.BattleState != BattleState.None ||
                        payload.Who is not NetPeer peer || !playerManager.TryGetPlayer(peer, out var player) ||
                        !hostRegistry.TryGet(mapEventId, out var assignment) ||
                        assignment.HostControllerId != player.ControllerId || assignment.Epoch != payload.What.HostEpoch)
                        return;

                    // A won boss duel surrenders the guards; the mission completion barrier commits the victory.
                    mapEvent.DefenderSide.IsSurrendered = true;
                    return;
                }

                // Skip if this side already surrendered — another pipeline (e.g. a PvP loser's
                // NetworkPlayerSurrendered) may have already applied it.
                if (mapEvent.GetMapEventSide(side).IsSurrendered)
                    return;

                mapEvent.DoSurrender(side);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkMapEventSurrender));
            }
        });
    }
}
