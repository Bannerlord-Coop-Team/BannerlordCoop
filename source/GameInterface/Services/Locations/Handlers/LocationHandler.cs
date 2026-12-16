using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.Locations.Patches;
using GameInterface.Services.ObjectManager;
using SandBox.GauntletUI.Menu;
using SandBox.View.Map;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.ViewModelCollection.GameMenu.Overlay;
using TaleWorlds.Core;

namespace GameInterface.Services.Locations.Handlers;

/// <summary>
/// Handler for <see cref="Location"/> roster and special item messages. Converts server-side
/// internal events into network broadcasts, and applies received broadcasts on clients.
/// </summary>
public class LocationHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;

    public LocationHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;

        messageBroker.Subscribe<LocationCharacterAdded>(Handle_LocationCharacterAdded);
        messageBroker.Subscribe<LocationCharacterRemoved>(Handle_LocationCharacterRemoved);
        messageBroker.Subscribe<AllLocationCharactersRemoved>(Handle_AllLocationCharactersRemoved);
        messageBroker.Subscribe<LocationSpecialItemAdded>(Handle_LocationSpecialItemAdded);
        messageBroker.Subscribe<LocationSpecialItemRemoved>(Handle_LocationSpecialItemRemoved);

        messageBroker.Subscribe<NetworkAddLocationCharacter>(Handle_NetworkAddLocationCharacter);
        messageBroker.Subscribe<NetworkRemoveLocationCharacter>(Handle_NetworkRemoveLocationCharacter);
        messageBroker.Subscribe<NetworkRemoveAllLocationCharacters>(Handle_NetworkRemoveAllLocationCharacters);
        messageBroker.Subscribe<NetworkAddLocationSpecialItem>(Handle_NetworkAddLocationSpecialItem);
        messageBroker.Subscribe<NetworkRemoveLocationSpecialItem>(Handle_NetworkRemoveLocationSpecialItem);
        messageBroker.Subscribe<NetworkLocationRosterSnapshot>(Handle_NetworkLocationRosterSnapshot);

        messageBroker.Subscribe<PlayerHeroChanged>(Handle_PlayerHeroChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<LocationCharacterAdded>(Handle_LocationCharacterAdded);
        messageBroker.Unsubscribe<LocationCharacterRemoved>(Handle_LocationCharacterRemoved);
        messageBroker.Unsubscribe<AllLocationCharactersRemoved>(Handle_AllLocationCharactersRemoved);
        messageBroker.Unsubscribe<LocationSpecialItemAdded>(Handle_LocationSpecialItemAdded);
        messageBroker.Unsubscribe<LocationSpecialItemRemoved>(Handle_LocationSpecialItemRemoved);

        messageBroker.Unsubscribe<NetworkAddLocationCharacter>(Handle_NetworkAddLocationCharacter);
        messageBroker.Unsubscribe<NetworkRemoveLocationCharacter>(Handle_NetworkRemoveLocationCharacter);
        messageBroker.Unsubscribe<NetworkRemoveAllLocationCharacters>(Handle_NetworkRemoveAllLocationCharacters);
        messageBroker.Unsubscribe<NetworkAddLocationSpecialItem>(Handle_NetworkAddLocationSpecialItem);
        messageBroker.Unsubscribe<NetworkRemoveLocationSpecialItem>(Handle_NetworkRemoveLocationSpecialItem);
        messageBroker.Unsubscribe<NetworkLocationRosterSnapshot>(Handle_NetworkLocationRosterSnapshot);

        messageBroker.Unsubscribe<PlayerHeroChanged>(Handle_PlayerHeroChanged);
    }

    private void Handle_LocationCharacterAdded(MessagePayload<LocationCharacterAdded> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetIdWithLogging(obj.Location, out var locationId) == false) return;
        if (objectManager.TryGetIdWithLogging(obj.Character, out var characterId) == false) return;

        // A failed lookup is logged but the entry still broadcasts without that optional field.
        string originPartyId = null;
        if (obj.OriginParty != null)
        {
            objectManager.TryGetIdWithLogging(obj.OriginParty, out originPartyId);
        }

        string specialItemId = null;
        if (obj.SpecialItem != null)
        {
            objectManager.TryGetIdWithLogging(obj.SpecialItem, out specialItemId);
        }

        var data = new LocationCharacterData(
            locationId,
            characterId,
            originPartyId,
            specialItemId,
            obj.SpawnTag,
            obj.ActionSetCode,
            obj.BehaviorsMethodName,
            obj.CharacterRelation,
            obj.FixedLocation,
            obj.UseCivilianEquipment,
            entryId: obj.EntryId);

        network.SendAll(new NetworkAddLocationCharacter(data));
    }

    private void Handle_LocationCharacterRemoved(MessagePayload<LocationCharacterRemoved> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetIdWithLogging(obj.Location, out var locationId) == false) return;
        if (objectManager.TryGetIdWithLogging(obj.Character, out var characterId) == false) return;

        network.SendAll(new NetworkRemoveLocationCharacter(locationId, characterId));
    }

    private void Handle_AllLocationCharactersRemoved(MessagePayload<AllLocationCharactersRemoved> payload)
    {
        if (objectManager.TryGetIdWithLogging(payload.What.Location, out var locationId) == false) return;

        network.SendAll(new NetworkRemoveAllLocationCharacters(locationId));
    }

    private void Handle_LocationSpecialItemAdded(MessagePayload<LocationSpecialItemAdded> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetIdWithLogging(obj.Location, out var locationId) == false) return;
        if (objectManager.TryGetIdWithLogging(obj.Item, out var itemId) == false) return;

        network.SendAll(new NetworkAddLocationSpecialItem(locationId, itemId));
    }

    private void Handle_LocationSpecialItemRemoved(MessagePayload<LocationSpecialItemRemoved> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetIdWithLogging(obj.Location, out var locationId) == false) return;
        if (objectManager.TryGetIdWithLogging(obj.Item, out var itemId) == false) return;

        network.SendAll(new NetworkRemoveLocationSpecialItem(locationId, itemId));
    }

    private void Handle_NetworkAddLocationCharacter(MessagePayload<NetworkAddLocationCharacter> payload)
    {
        var data = payload.What.Data;

        // Safe so a failed add cannot cancel the other receives queued in the same drain.
        GameThread.RunSafe(() =>
        {
            using (new AllowedThread())
            {
                if (TryCreateFromData(data, out var location, out var locationCharacter) == false) return;

                LocationCharacterListPatches.AddLocationCharacter(location, locationCharacter, data.EntryId);
            }
        });
    }

    private void Handle_NetworkRemoveLocationCharacter(MessagePayload<NetworkRemoveLocationCharacter> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetObjectWithLogging(obj.LocationId, out Location location) == false) return;
        if (objectManager.TryGetObjectWithLogging(obj.CharacterId, out CharacterObject character) == false) return;

        LocationCharacterListPatches.RemoveLocationCharacter(location, character);
    }

    private void Handle_NetworkRemoveAllLocationCharacters(MessagePayload<NetworkRemoveAllLocationCharacters> payload)
    {
        if (objectManager.TryGetObjectWithLogging(payload.What.LocationId, out Location location) == false) return;

        LocationCharacterListPatches.RemoveAllLocationCharacters(location);
    }

    private void Handle_NetworkAddLocationSpecialItem(MessagePayload<NetworkAddLocationSpecialItem> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetObjectWithLogging(obj.LocationId, out Location location) == false) return;
        if (objectManager.TryGetObjectWithLogging(obj.ItemId, out ItemObject item) == false) return;

        LocationSpecialItemsPatches.AddSpecialItem(location, item);
    }

    private void Handle_NetworkRemoveLocationSpecialItem(MessagePayload<NetworkRemoveLocationSpecialItem> payload)
    {
        var obj = payload.What;

        if (objectManager.TryGetObjectWithLogging(obj.LocationId, out Location location) == false) return;
        if (objectManager.TryGetObjectWithLogging(obj.ItemId, out ItemObject item) == false) return;

        LocationSpecialItemsPatches.RemoveSpecialItem(location, item);
    }

    private void Handle_NetworkLocationRosterSnapshot(MessagePayload<NetworkLocationRosterSnapshot> payload)
    {
        // The server is the snapshot's source of truth and never applies one.
        if (ModInformation.IsServer) return;

        var obj = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.SettlementId, out var settlement)) return;

            var locationComplex = settlement.LocationComplex;
            if (locationComplex == null) return;

            using (new AllowedThread())
            {
                ReconcileSettlementRosters(locationComplex, obj.Entries ?? Array.Empty<LocationCharacterData>());
            }

            if (Settlement.CurrentSettlement != settlement) return;

            // Update settlement overlay if relevant to this client
            var overlay = MapScreen.Instance?._menuViewContext?.GetMenuView<GauntletMenuOverlayBaseView>()?._overlayDataSource as SettlementMenuOverlayVM;
            if (overlay?._settlement == settlement)
            {
                overlay.Refresh();
            }

            // Update menu options. Certain options can remain unavailable like entering a keep
            var menuContext = Campaign.Current?.CurrentMenuContext;
            if (menuContext?.GameMenu != null)
            {
                Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(menuContext);
            }
        });
    }

    private void Handle_PlayerHeroChanged(MessagePayload<PlayerHeroChanged> obj)
    {
        if (ModInformation.IsServer) return;

        GameThread.RunSafe(() =>
        {
            var settlement = Settlement.CurrentSettlement;
            if (Hero.MainHero.IsPrisoner || settlement == null || settlement.IsUnderSiege) return;

            if (!objectManager.TryGetIdWithLogging(settlement, out var currentSettlementId)) return;

            network.SendAll(new NetworkRequestLocationRosterSnapshot(currentSettlementId));
        });
    }

    /// <summary>
    /// Diffs each location's synced entries against the snapshot and applies only the difference.
    /// A wholesale clear-and-rebuild would respawn agents for entries a running mission already
    /// spawned and would wipe locally generated ambient entries, so only synced entries are managed.
    /// </summary>
    private void ReconcileSettlementRosters(LocationComplex locationComplex, LocationCharacterData[] entries)
    {
        var entriesByLocation = entries
            .Where(entry => entry?.LocationId != null)
            .GroupBy(entry => entry.LocationId)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var location in locationComplex.GetListOfLocations())
        {
            if (objectManager.TryGetId(location, out var locationId) == false)
            {
                Logger.Warning("Skipping roster snapshot for unregistered location {Location}", location.StringId);
                continue;
            }

            entriesByLocation.TryGetValue(locationId, out var desiredEntries);

            var (toRemove, toAdd, toConfirm) = PairWithSnapshot(
                CollectSyncedEntries(location), desiredEntries ?? Enumerable.Empty<LocationCharacterData>());

            // Confirms first, since a removal's mission notify can throw.
            foreach (var entry in toConfirm)
            {
                SyncedLocationCharacters.Confirm(entry);
            }

            foreach (var entry in toRemove)
            {
                if (entry.Character == null || !objectManager.TryGetId(entry.Character, out _))
                {
                    Logger.Warning(
                        "Removing synced entry {EntryId} from {Location}: character {Character} is unregistered",
                        SyncedLocationCharacters.GetEntryId(entry), locationId, entry.Character?.StringId);
                }
                LocationCharacterListPatches.RemoveEntry(location, entry);
            }

            foreach (var missing in toAdd)
            {
                if (TryCreateFromData(missing, out var entryLocation, out var locationCharacter) == false) continue;

                LocationCharacterListPatches.AddEntry(entryLocation, locationCharacter, missing.EntryId);
            }
        }
    }

    private List<SyncedRosterEntry> CollectSyncedEntries(Location location)
    {
        var syncedEntries = new List<SyncedRosterEntry>();
        foreach (var entry in location.GetCharacterList().Where(SyncedLocationCharacters.IsSynced))
        {
            // A character with no registered id keeps a null key, which no snapshot row has.
            string characterId = null;
            if (entry.Character != null && objectManager.TryGetId(entry.Character, out var id))
            {
                characterId = id;
            }

            syncedEntries.Add(new SyncedRosterEntry(entry, characterId,
                SyncedLocationCharacters.GetEntryId(entry), SyncedLocationCharacters.IsUnconfirmed(entry)));
        }
        return syncedEntries;
    }

    /// <summary>A synced entry a client holds, with the key <see cref="PairWithSnapshot"/> matches on.</summary>
    internal readonly struct SyncedRosterEntry
    {
        public SyncedRosterEntry(LocationCharacter entry, string characterId, string entryId, bool unconfirmed)
        {
            Entry = entry;
            CharacterId = characterId;
            EntryId = entryId;
            Unconfirmed = unconfirmed;
        }

        public LocationCharacter Entry { get; }
        public string CharacterId { get; }
        public string EntryId { get; }
        public bool Unconfirmed { get; }
    }

    /// <summary>Pairs by character and entry id so NPCs sharing a template keep their own entries. An
    /// unconfirmed (rebuilt puppet) entry is confirmed by a matching row and is never removed without one.</summary>
    internal static (
        List<LocationCharacter> ToRemove, List<LocationCharacterData> ToAdd, List<LocationCharacter> ToConfirm)
        PairWithSnapshot(
            IEnumerable<SyncedRosterEntry> current,
            IEnumerable<LocationCharacterData> desired)
    {
        var desiredByEntry = new Dictionary<(string CharacterId, string EntryId), Queue<LocationCharacterData>>();
        foreach (var row in desired)
        {
            var key = (row.CharacterId, row.EntryId);
            if (desiredByEntry.TryGetValue(key, out var queue) == false)
            {
                queue = new Queue<LocationCharacterData>();
                desiredByEntry[key] = queue;
            }
            queue.Enqueue(row);
        }

        var toRemove = new List<LocationCharacter>();
        var toConfirm = new List<LocationCharacter>();
        foreach (var synced in current)
        {
            if (desiredByEntry.TryGetValue((synced.CharacterId, synced.EntryId), out var queue) && queue.Count > 0)
            {
                // Entry already present; consume its snapshot row.
                queue.Dequeue();
                if (synced.Unconfirmed) toConfirm.Add(synced.Entry);
                continue;
            }

            // A puppet rebuilt before its server add can meet an older snapshot that lacks it.
            if (!synced.Unconfirmed) toRemove.Add(synced.Entry);
        }

        return (toRemove, desiredByEntry.Values.SelectMany(queue => queue).ToList(), toConfirm);
    }

    private bool TryCreateFromData(LocationCharacterData data, out Location location, out LocationCharacter locationCharacter)
    {
        locationCharacter = null;

        if (objectManager.TryGetObjectWithLogging(data.LocationId, out location) == false) return false;
        if (objectManager.TryGetObjectWithLogging(data.CharacterId, out CharacterObject character) == false) return false;

        // Players are represented inside interiors by the P2P mission layer (their controllable agent),
        // not by the server-authoritative location roster. Spawning a roster copy of a player hero
        // produces a second, frozen duplicate alongside the P2P agent — so never roster-spawn one.
        if (character.IsHero && character.HeroObject != null && character.HeroObject.IsPlayerHero())
        {
            Logger.Debug("Skipping location roster spawn for player hero {Hero} — represented via P2P", character.StringId);
            return false;
        }

        // A failed lookup is logged but still degrades gracefully: the entry is created with a
        // SimpleAgentOrigin / without the item rather than being dropped.
        MobileParty originParty = null;
        if (string.IsNullOrEmpty(data.OriginPartyId) == false)
        {
            objectManager.TryGetObjectWithLogging(data.OriginPartyId, out originParty);
        }

        ItemObject specialItem = null;
        if (string.IsNullOrEmpty(data.SpecialItemId) == false)
        {
            objectManager.TryGetObjectWithLogging(data.SpecialItemId, out specialItem);
        }

        locationCharacter = LocationCharacterFactory.Create(
            character,
            originParty,
            specialItem,
            data.SpawnTag,
            data.ActionSetCode,
            data.BehaviorsMethodName,
            data.CharacterRelation,
            data.FixedLocation,
            data.UseCivilianEquipment,
            data.PrefabBones,
            data.PrefabNames);

        return true;
    }
}
