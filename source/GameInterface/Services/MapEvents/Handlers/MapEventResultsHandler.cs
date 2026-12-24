using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEventParties;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.TroopRosters.Data;
using Serilog;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Handlers;

internal class MapEventResultsHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<MapEventResultsHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IMapEventResultsInterface mapEventResultsInterface;
    private readonly IMapEventInitializationBarrier initializationBarrier;
    private readonly IMapEventContributionBarrier contributionBarrier;
    private readonly IPlayerManager playerManager;
    private readonly ConditionalWeakTable<MapEvent, HashSet<string>> receivedHideoutResults = new();

    public MapEventResultsHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IMapEventResultsInterface mapEventResultsInterface,
        IMapEventInitializationBarrier initializationBarrier,
        IMapEventContributionBarrier contributionBarrier,
        IPlayerManager playerManager)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.mapEventResultsInterface = mapEventResultsInterface;
        this.initializationBarrier = initializationBarrier;
        this.contributionBarrier = contributionBarrier;
        this.playerManager = playerManager;

        messageBroker.Subscribe<CommitMapEventResults>(Handle_CommitMapEventResults);
        messageBroker.Subscribe<NetworkCommitMapEventResults>(Handle_NetworkCommitMapEventResults);
        messageBroker.Subscribe<MapEventContributionFlushRequested>(Handle_MapEventContributionFlushRequested);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CommitMapEventResults>(Handle_CommitMapEventResults);
        messageBroker.Unsubscribe<NetworkCommitMapEventResults>(Handle_NetworkCommitMapEventResults);
        messageBroker.Unsubscribe<MapEventContributionFlushRequested>(Handle_MapEventContributionFlushRequested);
    }

    private void Handle_MapEventContributionFlushRequested(
        MessagePayload<MapEventContributionFlushRequested> payload)
    {
        if (ModInformation.IsClient) return;

        // Keep this inline so the publishing patch cannot continue into result or teardown before the flush.
        if (payload.What.MapEventParty != null)
            contributionBarrier.Flush(payload.What.MapEventParty);
        else
            contributionBarrier.Flush(payload.What.MapEvent);
    }

    private void Handle_CommitMapEventResults(MessagePayload<CommitMapEventResults> obj)
    {
        var mapEvent = obj.What.MapEvent;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId)) return;
            if (mapEvent.EventType == MapEvent.BattleTypes.Hideout && mapEvent._mapEventResultsApplied) return;
            // Native never applies results for a send troops raid, won or lost, so it gets no loot or xp.
            // The skip stays here, not in Prefix_OnBattleWon, because the hideout clear still records its participants from this event.
            if (mapEvent.IsSendTroopsHideout()) return;

            contributionBarrier.Flush(mapEvent);
            mapEventResultsInterface.CalculateAndCommitMapEventResults(mapEvent, out NetworkPlayerLootData networkPlayerLootData);

            foreach (var player in playerManager.Players)
            {
                if (!playerManager.TryGetPeer(player.ControllerId, out var peer) ||
                    !TryGetPlayerMapEventParty(mapEvent, player.MobilePartyId, out var playerMapEventParty, out var playerSide) ||
                    !objectManager.TryGetIdWithLogging(playerMapEventParty, out var playerMapEventPartyId))
                {
                    continue;
                }

                var prisoners = default(TroopRosterData);
                if (playerSide == mapEvent.WinningSide)
                {
                    networkPlayerLootData.LootedPrisoners?.TryGetValue(playerMapEventPartyId, out prisoners);
                }

                messageBroker.Publish(this, new PlayerPrisonersLooted(player, prisoners));

                network.Send(peer, new NetworkCommitMapEventResults(
                    mapEventId,
                    mapEvent.WinningSide,
                    playerSide,
                    playerMapEventPartyId,
                    networkPlayerLootData));
            }
        });
    }

    private void Handle_NetworkCommitMapEventResults(MessagePayload<NetworkCommitMapEventResults> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MapEvent>(data.MapEventId, out var mapEvent)) return;

            // Only stage the encounter of a client whose own party fought this battle; an uninvolved client
            // (no open encounter, or one for something unrelated — a town visit, a conversation) must not
            // have its encounter state touched by another battle's results.
            var playerEncounter = PlayerEncounter.Current;
            if (playerEncounter == null || PlayerEncounter.Battle != mapEvent) return;

            if ((data.PlayerSide != BattleSideEnum.Attacker && data.PlayerSide != BattleSideEnum.Defender) ||
                string.IsNullOrEmpty(data.PlayerMapEventPartyId))
                return;

            if (mapEvent.EventType == MapEvent.BattleTypes.Hideout &&
                !receivedHideoutResults.GetValue(mapEvent, _ => new HashSet<string>()).Add(data.PlayerMapEventPartyId))
                return;

            mapEventResultsInterface.UnpackPlayerLootDataForParty(
                data.PlayerLootData,
                data.PlayerMapEventPartyId,
                out var lootedItems,
                out var lootedMembers,
                out var lootedPrisoners,
                out var lootedShips);

            bool playerWon = data.WinningSide == data.PlayerSide;
            if (playerWon && playerEncounter.ShowsOwnBattleLoot())
            {
                AddPrisonersToOwnLoot(playerEncounter, lootedPrisoners);
                return;
            }

            // Set the encounter state ahead to start at applying results when a winning player leaves the battle
            // CaptureHeroes is the first EncounterState that doesn't rely on the MapEvent, which is already destroyed when a player leaves a battle
            if (playerWon)
            {
                if (playerEncounter.EncounterState == PlayerEncounterState.PlayerVictory)
                    DiscardOwnLoot(playerEncounter);

                playerEncounter.EncounterState = PlayerEncounterState.CaptureHeroes;
            }
            else // Player defeat handled elsewhere, this only cares about player victories for giving loot to players
            {
                playerEncounter.EncounterState = PlayerEncounterState.End;
                initializationBarrier.RetainSimulationDefeat(mapEvent, MobileParty.MainParty?.Party);
            }

            using (new AllowedThread())
            {
                playerEncounter.RosterToReceiveLootItems.Add(lootedItems);
                playerEncounter.RosterToReceiveLootMembers.Add(lootedMembers);
                playerEncounter.RosterToReceiveLootPrisoners.Add(lootedPrisoners);
                playerEncounter.ReceivedLootShips.AddRange(lootedShips);
            }
        });
    }

    // A winner still in the talk after the victory generated items and freed troops that no screen showed yet. A client
    // never captures prisoners itself, and a battle with ships waits for the server.
    private static void DiscardOwnLoot(PlayerEncounter playerEncounter)
    {
        using (new AllowedThread())
        {
            playerEncounter.RosterToReceiveLootItems.Clear();
            playerEncounter.RosterToReceiveLootMembers.Clear();
        }
    }

    // The server's items and freed troops on top of the client's own would pay the winner twice, but the prisoners come only
    // from the server. The open screen of the freed troops empties both troop rosters when it closes, so nothing is added there.
    private static void AddPrisonersToOwnLoot(PlayerEncounter playerEncounter, TroopRoster prisoners)
    {
        bool talksToFreedLord = playerEncounter.EncounterState == PlayerEncounterState.FreeHeroes;
        bool showsItems = playerEncounter.EncounterState == PlayerEncounterState.LootShips;
        if (!talksToFreedLord && !showsItems) return;
        if (prisoners.Count == 0) return;

        // The open item screen holds on to its own roster; a new one keeps what the player leaves there from being offered again.
        if (showsItems) playerEncounter._alternativeRosterToReceiveLootItems = null;

        // The game picks the captured lords out of the prisoners only while this is null.
        playerEncounter._capturedHeroes = null;
        playerEncounter.EncounterState = PlayerEncounterState.CaptureHeroes;
        using (new AllowedThread())
            playerEncounter.RosterToReceiveLootPrisoners.Add(prisoners);
    }

    private bool TryGetPlayerMapEventParty(
        MapEvent mapEvent,
        string playerMobilePartyId,
        out MapEventParty playerMapEventParty,
        out BattleSideEnum playerSide)
    {
        playerMapEventParty = null;
        playerSide = BattleSideEnum.None;

        if (TryGetPlayerMapEventParty(mapEvent.AttackerSide, playerMobilePartyId, out playerMapEventParty))
        {
            playerSide = BattleSideEnum.Attacker;
            return true;
        }

        if (TryGetPlayerMapEventParty(mapEvent.DefenderSide, playerMobilePartyId, out playerMapEventParty))
        {
            playerSide = BattleSideEnum.Defender;
            return true;
        }

        return false;
    }

    private bool TryGetPlayerMapEventParty(
        MapEventSide mapEventSide,
        string playerMobilePartyId,
        out MapEventParty playerMapEventParty)
    {
        foreach (var mapEventParty in mapEventSide.Parties)
        {
            var mobileParty = mapEventParty.Party?.MobileParty;
            if (mobileParty == null ||
                !objectManager.TryGetId(mobileParty, out var mobilePartyId) ||
                mobilePartyId != playerMobilePartyId)
            {
                continue;
            }

            playerMapEventParty = mapEventParty;
            return true;
        }

        playerMapEventParty = null;
        return false;
    }
}
