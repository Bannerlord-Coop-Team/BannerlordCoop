using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Server.Services.Save.Messages;
using GameInterface.CoopSessionData;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Registry.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Players.Messages;
using GameInterface.Services.Save.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Coop.Core.Server.Services.Save.Handlers;

/// <summary>
/// Handles Coop specific saving and loading
/// </summary>
internal class SaveGameHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<SaveGameHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly ICoopSaveManager saveManager;
    private readonly ICoopSessionProvider coopSessionProvider;
    private readonly IPlayerManager playerRegistry;
    private readonly IPlayerPartyRestorer playerPartyRestorer;
    private readonly INetwork network;
    private readonly ISavedPlayerRegistrationSelector registrationSelector;
    private readonly HashSet<object> activeSaveSources = new HashSet<object>();

    private Player[] pendingPlayers;

    public SaveGameHandler(
        IMessageBroker messageBroker,
        ICoopSaveManager saveManager,
        ICoopSessionProvider coopSessionProvider,
        IPlayerManager playerRegistry,
        IPlayerPartyRestorer playerPartyRestorer,
        INetwork network,
        ISavedPlayerRegistrationSelector registrationSelector)
    {
        this.messageBroker = messageBroker;
        this.saveManager = saveManager;
        this.coopSessionProvider = coopSessionProvider;
        this.playerRegistry = playerRegistry;
        this.playerPartyRestorer = playerPartyRestorer;
        this.network = network;
        this.registrationSelector = registrationSelector;

        messageBroker.Subscribe<GameSaved>(Handle_GameSaved);
        messageBroker.Subscribe<GameLoaded>(Handle_GameLoaded);
        messageBroker.Subscribe<GameSaveStateChanged>(Handle_GameSaveStateChanged);

        messageBroker.Subscribe<AllGameObjectsRegistered>(Handle_AllGameObjectsRegistered);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<GameSaved>(Handle_GameSaved);
        messageBroker.Unsubscribe<GameLoaded>(Handle_GameLoaded);
        messageBroker.Unsubscribe<GameSaveStateChanged>(Handle_GameSaveStateChanged);

        messageBroker.Unsubscribe<AllGameObjectsRegistered>(Handle_AllGameObjectsRegistered);
    }

    private void Handle_GameSaveStateChanged(MessagePayload<GameSaveStateChanged> payload)
    {
        lock (activeSaveSources)
        {
            if (payload.What.IsSaving)
            {
                if (!activeSaveSources.Add(payload.Who) || activeSaveSources.Count != 1)
                    return;
            }
            else if (!activeSaveSources.Remove(payload.Who) || activeSaveSources.Count != 0)
            {
                return;
            }

            network.SendAll(new NetworkGameSaveStateChanged(payload.What.IsSaving));
        }
    }

    private void Handle_GameSaved(MessagePayload<GameSaved> obj)
    {
        var saveName = obj.What.SaveName;
        try
        {
            WriteCoopSession(saveName, obj.What.CampaignId);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to write the co-op session for save {SaveName}", saveName);
            messageBroker.Publish(this, new CoopSessionWritten(saveName, false));
            return;
        }

        messageBroker.Publish(this, new CoopSessionWritten(saveName, true));
    }

    private void WriteCoopSession(string saveName, string campaignId)
    {
        var current = coopSessionProvider.CoopSession;
        var empty = CoopSession.Empty;

        CoopSession session = new CoopSession(
            saveName,
            playerRegistry.Players.ToArray(),
            current?.CraftingPlayerData ?? empty.CraftingPlayerData,
            current?.WorkshopPlayerData ?? empty.WorkshopPlayerData,
            current?.CaravansPlayerData ?? empty.CaravansPlayerData,
            current?.AlleyPlayerData ?? empty.AlleyPlayerData,
            current?.InteractionsPlayerData ?? empty.InteractionsPlayerData,
            current?.TradePlayerData ?? empty.TradePlayerData,
            current?.InventoryPlayerData ?? empty.InventoryPlayerData,
            current?.HeroMeetingData ?? empty.HeroMeetingData,
            current?.AgingPlayerData ?? empty.AgingPlayerData,
            current?.NavalPlayerData ?? empty.NavalPlayerData,
            current?.ClanFinance ?? empty.ClanFinance,
            current?.PlayerTraitData ?? empty.PlayerTraitData,
            current?.OrderOfBattlePlayerData ?? empty.OrderOfBattlePlayerData,
            current?.StatisticsPlayerData ?? empty.StatisticsPlayerData,
            current?.IncidentsPlayerData ?? empty.IncidentsPlayerData,
            current?.ViewDataPlayerData ?? empty.ViewDataPlayerData,
            current?.BloodFeudPlayerData ?? empty.BloodFeudPlayerData,
            campaignId,
            current?.CompanionPlayerData ?? empty.CompanionPlayerData);

        coopSessionProvider.CoopSession = session;

        saveManager.SaveCoopSession(saveName, session);
    }

    private void Handle_GameLoaded(MessagePayload<GameLoaded> obj)
    {
        // Drop the sidecar before the provider gets the session, so a detected mismatch leaves nothing
        // for readers, the join snapshot or the next save.
        var loaded = DropIfFromAnotherCampaign(saveManager.LoadCoopSession(obj.What.SaveName), obj.What);
        var empty = CoopSession.Empty;

        var savedSession = new CoopSession(
            loaded?.UniqueGameId ?? obj.What.SaveName,
            loaded?.Players ?? empty.Players,
            loaded?.CraftingPlayerData ?? empty.CraftingPlayerData,
            loaded?.WorkshopPlayerData ?? empty.WorkshopPlayerData,
            loaded?.CaravansPlayerData ?? empty.CaravansPlayerData,
            loaded?.AlleyPlayerData ?? empty.AlleyPlayerData,
            loaded?.InteractionsPlayerData ?? empty.InteractionsPlayerData,
            loaded?.TradePlayerData ?? empty.TradePlayerData,
            loaded?.InventoryPlayerData ?? empty.InventoryPlayerData,
            loaded?.HeroMeetingData ?? empty.HeroMeetingData,
            loaded?.AgingPlayerData ?? empty.AgingPlayerData,
            loaded?.NavalPlayerData ?? empty.NavalPlayerData,
            loaded?.ClanFinance ?? empty.ClanFinance,
            loaded?.PlayerTraitData ?? empty.PlayerTraitData,
            loaded?.OrderOfBattlePlayerData ?? empty.OrderOfBattlePlayerData,
            loaded?.StatisticsPlayerData ?? empty.StatisticsPlayerData,
            loaded?.IncidentsPlayerData ?? empty.IncidentsPlayerData,
            loaded?.ViewDataPlayerData ?? empty.ViewDataPlayerData,
            loaded?.BloodFeudPlayerData ?? empty.BloodFeudPlayerData,
            loaded?.CampaignId,
            loaded?.CompanionPlayerData ?? empty.CompanionPlayerData);

        coopSessionProvider.CoopSession = savedSession;
        pendingPlayers = savedSession.Players;
    }

    // Object ids like Hero_Player repeat across campaigns, so a row from another campaign's sidecar
    // can bind a player to the wrong hero. Returns null when the sidecar belongs to another campaign.
    private static ICoopSession DropIfFromAnotherCampaign(ICoopSession loaded, GameLoaded loadedGame)
    {
        if (loaded == null) return null;

        var savedCampaignId = loaded.CampaignId;
        var loadedCampaignId = loadedGame.CampaignId;
        var playerCount = loaded.Players?.Count(player => player != null) ?? 0;
        if (IsUnknownCampaign(savedCampaignId) || IsUnknownCampaign(loadedCampaignId))
        {
            Logger.Warning(
                "Restoring the co-op session for save {SaveName} ({Count} saved registrations) without a campaign check: campaign id saved {SavedCampaignId}, loaded {LoadedCampaignId}",
                loadedGame.SaveName, playerCount, savedCampaignId, loadedCampaignId);
            return loaded;
        }

        if (savedCampaignId == loadedCampaignId) return loaded;

        Logger.Error(
            "Dropped the co-op session for save {SaveName} ({Count} saved registrations and all player data): it belongs to campaign {SavedCampaignId}, not the loaded campaign {LoadedCampaignId}",
            loadedGame.SaveName, playerCount, savedCampaignId, loadedCampaignId);
        return null;
    }

    // Sidecars written before the campaign id was stored have none, and saves older than 1.2.2 have
    // none until the game's OnLoad callback names them "oldSave".
    private static bool IsUnknownCampaign(string campaignId) => string.IsNullOrEmpty(campaignId) || campaignId == "oldSave";

    private void Handle_AllGameObjectsRegistered(MessagePayload<AllGameObjectsRegistered> obj)
    {
        var players = pendingPlayers;
        pendingPlayers = null;
        // Hosting a new campaign never loads a save, so there are no rows to restore.
        if (players == null) return;

        try
        {
            foreach (var player in registrationSelector.Select(players))
            {
                if (!TryRestoreRow(player, out var registration)) continue;

                if (!playerRegistry.AddPlayer(registration))
                    Logger.Warning(
                        "Skipped saved registration for controller {ControllerId} (hero {HeroId}): the player registry refused it",
                        registration.ControllerId, registration.HeroId);
            }
        }
        finally
        {
            // Saved parties can't be disbanded until this is published, so a failed restore publishes it too.
            messageBroker.Publish(this, new SavedPlayerRegistrationsRestored());
        }
    }

    private bool TryRestoreRow(Player player, out Player registration)
    {
        // The restorer calls vanilla party code, and one bad row must not cost every other player
        // their registration.
        bool restoredGraph;
        try
        {
            restoredGraph = playerPartyRestorer.TryRestore(player, out registration);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Skipped saved registration for controller {ControllerId} (hero {HeroId}): restoring its party threw",
                player.ControllerId, player.HeroId);
            registration = null;
            return false;
        }

        if (!restoredGraph)
        {
            Logger.Error(
                "Skipped saved registration for controller {ControllerId} (hero {HeroId}): " +
                "the player graph could not be restored",
                player.ControllerId,
                player.HeroId);
        }

        return restoredGraph;
    }
}
