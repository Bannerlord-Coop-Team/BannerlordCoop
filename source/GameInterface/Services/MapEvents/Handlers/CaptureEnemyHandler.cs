using Common;
using Common.Logging;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// Ends a battle as a win for the player who clicks "Capture the enemy.". The server leaves a battle with a connected
/// player to that player, so it checks the click against its own rosters and concludes the battle itself.
/// </summary>
internal class CaptureEnemyHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CaptureEnemyHandler>();
    private static readonly TextObject EnemyCanFightText = new("{=str_coop_encounter_enemy_can_fight}The enemy can still fight.");

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IBattleHostRegistry hostRegistry;
    private readonly IRetreatedMapEventPartyTracker retreatedPartyTracker;
    private readonly ICapturedBattleTracker capturedBattleTracker;
    private readonly IPlayerEncounterInterface playerEncounterInterface;

    public CaptureEnemyHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IBattleHostRegistry hostRegistry,
        IRetreatedMapEventPartyTracker retreatedPartyTracker,
        ICapturedBattleTracker capturedBattleTracker,
        IPlayerEncounterInterface playerEncounterInterface)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.hostRegistry = hostRegistry;
        this.retreatedPartyTracker = retreatedPartyTracker;
        this.capturedBattleTracker = capturedBattleTracker;
        this.playerEncounterInterface = playerEncounterInterface;

        messageBroker.Subscribe<CaptureEnemyAttempted>(Handle_CaptureEnemyAttempted);
        messageBroker.Subscribe<NetworkRequestCaptureEnemy>(Handle_NetworkRequestCaptureEnemy);
        messageBroker.Subscribe<NetworkCaptureEnemyDenied>(Handle_NetworkCaptureEnemyDenied);
        messageBroker.Subscribe<NetworkEnemyCaptured>(Handle_NetworkEnemyCaptured);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CaptureEnemyAttempted>(Handle_CaptureEnemyAttempted);
        messageBroker.Unsubscribe<NetworkRequestCaptureEnemy>(Handle_NetworkRequestCaptureEnemy);
        messageBroker.Unsubscribe<NetworkCaptureEnemyDenied>(Handle_NetworkCaptureEnemyDenied);
        messageBroker.Unsubscribe<NetworkEnemyCaptured>(Handle_NetworkEnemyCaptured);
    }

    private void Handle_CaptureEnemyAttempted(MessagePayload<CaptureEnemyAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId)) return;

        network.SendAll(new NetworkRequestCaptureEnemy(mapEventId));
    }

    private void Handle_NetworkRequestCaptureEnemy(MessagePayload<NetworkRequestCaptureEnemy> payload)
    {
        var peer = (NetPeer)payload.Who;
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() => TryCaptureEnemy(peer, mapEventId), context: nameof(Handle_NetworkRequestCaptureEnemy));
    }

    private void TryCaptureEnemy(NetPeer peer, string mapEventId)
    {
        // A reconnect can replace the peer while the request waits on the game thread.
        if (!playerManager.TryGetCurrentPlayer(peer, out var player))
        {
            Logger.Debug("Ignoring capture the enemy in {MapEventId} from stale or unregistered peer {Peer}", mapEventId, peer);
            return;
        }

        if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) return;

        // A second click, or a battle that ended or was left while the request travelled, needs no answer: that already
        // updates the player's menu.
        if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent) || !mapEvent.IsOpen() || party.MapEvent != mapEvent)
        {
            Logger.Debug("Ignoring capture the enemy from {PartyId}: not in open battle {MapEventId}", player.MobilePartyId, mapEventId);
            return;
        }

        if (IsDenied(mapEventId, party.Party.MapEventSide.OtherSide, out var reason))
        {
            Logger.Information("Denied capture the enemy in {MapEventId} to {PartyId}: {Reason}",
                mapEventId, player.MobilePartyId, reason);
            network.Send(peer, new NetworkCaptureEnemyDenied(mapEventId, reason));
            return;
        }

        var victory = party.Party.Side == BattleSideEnum.Attacker ? BattleState.AttackerVictory : BattleState.DefenderVictory;
        // The player takes the win here, so an earlier mission retreat must not cost them the prisoners and the loot.
        retreatedPartyTracker.MarkReentered(mapEvent, party.Party);
        network.SendAll(new NetworkEnemyCaptured(mapEventId));
        messageBroker.Publish(this, new AuthoritativeBattleConclusionRequested(
            mapEventId, victory, hostRegistry.CurrentEpochOrZero(mapEventId)));
    }

    private static bool IsDenied(string mapEventId, MapEventSide enemySide, out CaptureEnemyDeniedReason reason)
    {
        reason = CaptureEnemyDeniedReason.EnemyCanFight;
        if (enemySide.Parties.Any(enemy => CanFight(enemy.Party))) return true;
        if (!ServerBattleModeArbiter.TryGetMode(mapEventId, out var mode)) return false;

        reason = mode == BattleStartMode.Mission
            ? CaptureEnemyDeniedReason.MissionUnderway
            : CaptureEnemyDeniedReason.SimulationUnderway;
        return true;
    }

    // Matches vanilla's EncounterCaptureEnemyCondition: a settlement can never be captured this way, and a party without
    // healthy members or on a raft can't fight.
    private static bool CanFight(PartyBase party)
    {
        if (party.IsSettlement) return true;

        return party.NumberOfHealthyMembers > 0 && !party.MobileParty.IsInRaftState;
    }

    private void Handle_NetworkEnemyCaptured(MessagePayload<NetworkEnemyCaptured> payload)
    {
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging<MapEvent>(mapEventId, out var mapEvent))
                capturedBattleTracker.MarkCaptured(mapEvent);
        }, context: nameof(Handle_NetworkEnemyCaptured));
    }

    private void Handle_NetworkCaptureEnemyDenied(MessagePayload<NetworkCaptureEnemyDenied> payload)
    {
        var denied = payload.What;
        GameThread.RunSafe(() =>
        {
            // The player can leave the battle before the answer arrives.
            if (!objectManager.TryGetObject<MapEvent>(denied.MapEventId, out var mapEvent) ||
                !playerEncounterInterface.IsCurrentBattle(mapEvent))
            {
                Logger.Debug("Ignoring the denied capture in {MapEventId}: the player is no longer in that battle", denied.MapEventId);
                return;
            }

            messageBroker.Publish(this, new ShowLocalizedInformation(GetText(denied.Reason)));
        }, context: nameof(Handle_NetworkCaptureEnemyDenied));
    }

    private static TextObject GetText(CaptureEnemyDeniedReason reason) => reason switch
    {
        CaptureEnemyDeniedReason.MissionUnderway => BattleModeTexts.BattleUnderway,
        CaptureEnemyDeniedReason.SimulationUnderway => BattleModeTexts.SimulationUnderway,
        _ => EnemyCanFightText,
    };
}
