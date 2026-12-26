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
using System;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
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
    private static readonly TextObject WinNotWrittenText = new("{=str_coop_encounter_capture_failed}The server could not end the battle. Try again.");

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly ICaptureEnemyRule captureEnemyRule;
    private readonly IRetreatedMapEventPartyTracker retreatedPartyTracker;
    private readonly IBattleConcluder battleConcluder;
    private readonly IPlayerEncounterInterface playerEncounterInterface;
    private readonly IEncounterMenuConditionRefresher menuRefresher;

    public CaptureEnemyHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        ICaptureEnemyRule captureEnemyRule,
        IRetreatedMapEventPartyTracker retreatedPartyTracker,
        IBattleConcluder battleConcluder,
        IPlayerEncounterInterface playerEncounterInterface,
        IEncounterMenuConditionRefresher menuRefresher)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.captureEnemyRule = captureEnemyRule;
        this.retreatedPartyTracker = retreatedPartyTracker;
        this.battleConcluder = battleConcluder;
        this.playerEncounterInterface = playerEncounterInterface;
        this.menuRefresher = menuRefresher;

        messageBroker.Subscribe<CaptureEnemyAttempted>(Handle_CaptureEnemyAttempted);
        messageBroker.Subscribe<NetworkRequestCaptureEnemy>(Handle_NetworkRequestCaptureEnemy);
        messageBroker.Subscribe<NetworkCaptureEnemyDenied>(Handle_NetworkCaptureEnemyDenied);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CaptureEnemyAttempted>(Handle_CaptureEnemyAttempted);
        messageBroker.Unsubscribe<NetworkRequestCaptureEnemy>(Handle_NetworkRequestCaptureEnemy);
        messageBroker.Unsubscribe<NetworkCaptureEnemyDenied>(Handle_NetworkCaptureEnemyDenied);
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

        // A second click can arrive after the first one ended the battle.
        if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent))
        {
            Logger.Debug("Ignoring capture the enemy from {PartyId}: battle {MapEventId} is gone", player.MobilePartyId, mapEventId);
            return;
        }

        var decision = captureEnemyRule.Evaluate(mapEvent, mapEventId, party.Party, out var reason);
        Logger.Information("Capture the enemy in {MapEventId} by {PartyId}: {Decision}", mapEventId, player.MobilePartyId, decision);
        switch (decision)
        {
            case BattleConclusionDecision.Deny:
                network.Send(peer, new NetworkCaptureEnemyDenied(mapEventId, reason));
                break;
            case BattleConclusionDecision.Conclude:
                // The player takes the win here, so an earlier mission retreat must not cost them the prisoners and the loot.
                bool hadRetreated = retreatedPartyTracker.IsRetreated(mapEvent, party.Party);
                retreatedPartyTracker.ClearRetreat(mapEvent, party.Party);
                if (battleConcluder.TryConclude(mapEventId, party.Party.Side.ToVictoryState(), hostEpoch: null)) break;

                // The battle is still open. A teammate's later win must not count the retreat as taken back.
                if (hadRetreated) retreatedPartyTracker.MarkRetreated(mapEvent, party.Party);
                network.Send(peer, new NetworkCaptureEnemyDenied(mapEventId, BattleConclusionDeniedReason.WinNotWritten));
                break;
        }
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
            menuRefresher.RefreshForMapEvent(mapEvent);
        }, context: nameof(Handle_NetworkCaptureEnemyDenied));
    }

    private static TextObject GetText(BattleConclusionDeniedReason reason) => reason switch
    {
        BattleConclusionDeniedReason.EnemyCanFight => EnemyCanFightText,
        BattleConclusionDeniedReason.BattleUnderway => BattleModeRegistry.MissionUnderwayText,
        BattleConclusionDeniedReason.WinNotWritten => WinNotWrittenText,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null)
    };
}
