using Common;
using Common.Logging;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// Ends a battle as a win for the player who clicks "Capture the enemy.". The server doesn't end a battle with a connected
/// player by itself, so the click has to ask for it. The server decides on its own rosters, because the client's can be
/// out of date.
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
    private readonly ICaptureEnemyTracker captureEnemyTracker;

    public CaptureEnemyHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IBattleHostRegistry hostRegistry,
        IRetreatedMapEventPartyTracker retreatedPartyTracker,
        ICaptureEnemyTracker captureEnemyTracker)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.hostRegistry = hostRegistry;
        this.retreatedPartyTracker = retreatedPartyTracker;
        this.captureEnemyTracker = captureEnemyTracker;

        messageBroker.Subscribe<CaptureEnemyAttempted>(Handle_CaptureEnemyAttempted);
        messageBroker.Subscribe<NetworkRequestCaptureEnemy>(Handle_NetworkRequestCaptureEnemy);
        messageBroker.Subscribe<NetworkEnemyCaptured>(Handle_NetworkEnemyCaptured);
        messageBroker.Subscribe<NetworkCaptureEnemyAnswered>(Handle_NetworkCaptureEnemyAnswered);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CaptureEnemyAttempted>(Handle_CaptureEnemyAttempted);
        messageBroker.Unsubscribe<NetworkRequestCaptureEnemy>(Handle_NetworkRequestCaptureEnemy);
        messageBroker.Unsubscribe<NetworkEnemyCaptured>(Handle_NetworkEnemyCaptured);
        messageBroker.Unsubscribe<NetworkCaptureEnemyAnswered>(Handle_NetworkCaptureEnemyAnswered);
    }

    /// <summary>[Client] Asks the server for the win. The menu waits until it has answered.</summary>
    private void Handle_CaptureEnemyAttempted(MessagePayload<CaptureEnemyAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId)) return;

        captureEnemyTracker.StartWaiting(PlayerEncounter.Current);
        network.SendAll(new NetworkRequestCaptureEnemy(mapEventId));
    }

    /// <summary>[Server] Captures the enemy or refuses, and always answers.</summary>
    private void Handle_NetworkRequestCaptureEnemy(MessagePayload<NetworkRequestCaptureEnemy> payload)
    {
        var peer = (NetPeer)payload.Who;
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() =>
        {
            CaptureEnemyDeniedReason? deniedReason = null;
            try
            {
                deniedReason = CaptureEnemy(peer, mapEventId);
            }
            finally
            {
                // Last, so a winner has the loot before the menu is free again, and even after an error, because the
                // player can't leave the menu without it.
                network.Send(peer, new NetworkCaptureEnemyAnswered(deniedReason));
            }
        }, context: nameof(Handle_NetworkRequestCaptureEnemy));
    }

    /// <summary>Returns why the click is refused, or null when the enemy is captured or there is nothing left to capture.</summary>
    private CaptureEnemyDeniedReason? CaptureEnemy(NetPeer peer, string mapEventId)
    {
        // A reconnect can replace the peer while the request waits on the game thread.
        if (!playerManager.TryGetCurrentPlayer(peer, out var player))
        {
            Logger.Debug("Ignoring capture the enemy in {MapEventId} from stale or unregistered peer {Peer}", mapEventId, peer);
            return null;
        }

        if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) return null;

        // Nothing to tell the player: the end of the battle, or their own leave, already updates the menu. The second of
        // two clicks on one side lands here too.
        if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent) || !mapEvent.IsOpen() || party.MapEvent != mapEvent)
        {
            Logger.Debug("Ignoring capture the enemy from {PartyId}: not in open battle {MapEventId}", player.MobilePartyId, mapEventId);
            return null;
        }

        var enemyCanFight = party.Party.MapEventSide.OtherSide.Parties.Any(enemy => CanFight(enemy.Party));
        ServerBattleModeArbiter.TryGetMode(mapEventId, out var mode);
        if (GetDeniedReason(enemyCanFight, mode) is { } reason)
        {
            Logger.Information("Denied capture the enemy in {MapEventId} to {PartyId}: {Reason}",
                mapEventId, player.MobilePartyId, reason);
            return reason;
        }

        // Both must come before the conclusion: it hands out the loot and removes the battle on every client.
        // The player takes the win here, so an earlier mission retreat must not cost them the prisoners and the loot.
        retreatedPartyTracker.MarkReentered(mapEvent, party.Party);
        network.SendAll(new NetworkEnemyCaptured(mapEventId));

        var victory = party.Party.Side == BattleSideEnum.Attacker ? BattleState.AttackerVictory : BattleState.DefenderVictory;
        messageBroker.Publish(this, new AuthoritativeBattleConclusionRequested(
            mapEventId, victory, hostRegistry.CurrentEpochOrZero(mapEventId)));
        return null;
    }

    /// <summary>Returns null when nothing speaks against the capture.</summary>
    internal static CaptureEnemyDeniedReason? GetDeniedReason(bool enemyCanFight, BattleStartMode mode)
    {
        if (enemyCanFight) return CaptureEnemyDeniedReason.EnemyCanFight;

        return mode switch
        {
            BattleStartMode.Mission => CaptureEnemyDeniedReason.MissionUnderway,
            BattleStartMode.Simulation => CaptureEnemyDeniedReason.SimulationUnderway,
            _ => null,
        };
    }

    // Matches vanilla's EncounterCaptureEnemyCondition: a settlement can never be captured this way, and a party without
    // healthy members or on a raft can't fight.
    private static bool CanFight(PartyBase party)
    {
        if (party.IsSettlement) return true;

        return party.NumberOfHealthyMembers > 0 && !party.MobileParty.IsInRaftState;
    }

    /// <summary>[Client] Notes that the battle is about to end for a click, so its winners wait for their loot.</summary>
    private void Handle_NetworkEnemyCaptured(MessagePayload<NetworkEnemyCaptured> payload)
    {
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging<MapEvent>(mapEventId, out var mapEvent))
                captureEnemyTracker.MarkEnemyCaptured(mapEvent);
        }, context: nameof(Handle_NetworkEnemyCaptured));
    }

    /// <summary>[Client] Frees the menu again and says why when the server refused.</summary>
    private void Handle_NetworkCaptureEnemyAnswered(MessagePayload<NetworkCaptureEnemyAnswered> payload)
    {
        var deniedReason = payload.What.DeniedReason;
        GameThread.RunSafe(() =>
        {
            // The battle can end another way before the answer arrives, and close the encounter the click came from.
            var encounter = PlayerEncounter.Current;
            if (encounter == null || !captureEnemyTracker.TryStopWaiting(encounter))
            {
                Logger.Debug("Ignoring the answer to capture the enemy: its encounter is closed");
                return;
            }

            if (deniedReason is { } reason)
                messageBroker.Publish(this, new ShowLocalizedInformation(GetText(reason)));
        }, context: nameof(Handle_NetworkCaptureEnemyAnswered));
    }

    private static TextObject GetText(CaptureEnemyDeniedReason reason) => reason switch
    {
        CaptureEnemyDeniedReason.MissionUnderway => BattleModeTexts.BattleUnderway,
        CaptureEnemyDeniedReason.SimulationUnderway => BattleModeTexts.SimulationUnderway,
        _ => EnemyCanFightText,
    };
}
