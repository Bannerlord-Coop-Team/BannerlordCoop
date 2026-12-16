using Common.Messaging;
using GameInterface.Services.Locations.Messages;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>Gives each synced NPC a stable entry id, since entries can share a template and shift on removal.
/// The server issues ids at an entry's first send; heroes get none. Clients register received entries, heroes
/// with a null id, and rebuilt puppet entries. Local ambience is never registered.</summary>
public interface ILocationNpcRoster : IGameAbstraction
{
    /// <summary>The server assigns an entry id on the first add or snapshot. Heroes already have their own id.</summary>
    string AssignEntryId(LocationCharacter entry);
    string GetEntryId(LocationCharacter entry);
    bool IsSynced(LocationCharacter entry);
    void Register(LocationCharacter entry, string entryId);

    /// <summary>Registers a rebuilt puppet entry that an older snapshot must not remove.</summary>
    void RegisterUnconfirmed(LocationCharacter entry, string entryId);
    bool IsUnconfirmed(LocationCharacter entry);
    void Confirm(LocationCharacter entry);

    void Unregister(LocationCharacter entry);
    LocationCharacter FindById(Location location, string entryId);

    /// <summary>Finds an entry by id in the location, or else in another location of its settlement, and sets
    /// the location to the one holding it. A passage move on the host leaves the server's entry in the source.</summary>
    LocationCharacter FindByIdInSettlement(ref Location location, string entryId);

    /// <summary>Finds an entry for the template, preferring synced ones so a broadcast removal never takes a
    /// local ambient entry. Falls back to any unregistered match, such as a hero or an NPC not yet sent.</summary>
    LocationCharacter Find(Location location, CharacterObject character);

    /// <summary>Removes one server NPC by entry id and publishes the confirmed removal.</summary>
    bool TryRemoveMissionNpc(Location location, string entryId);

    /// <summary>Remembers a server-removed entry id, so a late puppet record cannot bring that NPC back.</summary>
    void RecordRemoved(string entryId);
    bool WasRemoved(string entryId);
}

/// <inheritdoc cref="ILocationNpcRoster"/>
internal sealed class LocationNpcRoster : ILocationNpcRoster
{
    private readonly IMessageBroker messageBroker;
    private readonly ConditionalWeakTable<LocationCharacter, SyncedEntry> syncedCharacters = new();
    // Server-removed ids. They come from a counter, so a removed id is never issued again.
    private readonly HashSet<string> removedEntryIds = new();
    private long nextEntryId;

    public LocationNpcRoster(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    /// <summary>The sync state of one entry: its entry id and whether it is a rebuilt puppet entry still awaiting server confirmation.</summary>
    private sealed class SyncedEntry
    {
        public SyncedEntry(string entryId, bool unconfirmed)
        {
            EntryId = entryId;
            Unconfirmed = unconfirmed;
        }

        public string EntryId { get; }

        // A rebuilt puppet entry that no server add or snapshot row has matched yet.
        public bool Unconfirmed { get; set; }
    }

    public string AssignEntryId(LocationCharacter entry)
    {
        if (entry.Character.IsHero) return null;

        // Adds an id only when the entry has none, so later snapshots reuse it.
        return syncedCharacters.GetValue(entry, _ => new SyncedEntry((++nextEntryId).ToString(), unconfirmed: false))
            .EntryId;
    }

    public string GetEntryId(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out var synced) ? synced.EntryId : null;

    public bool IsSynced(LocationCharacter entry) => syncedCharacters.TryGetValue(entry, out _);

    public void Register(LocationCharacter entry, string entryId)
    {
        syncedCharacters.Remove(entry);
        syncedCharacters.Add(entry, new SyncedEntry(entryId, unconfirmed: false));
    }

    public void RegisterUnconfirmed(LocationCharacter entry, string entryId)
    {
        syncedCharacters.Remove(entry);
        syncedCharacters.Add(entry, new SyncedEntry(entryId, unconfirmed: true));
    }

    public bool IsUnconfirmed(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out var synced) && synced.Unconfirmed;

    public void Confirm(LocationCharacter entry)
    {
        if (syncedCharacters.TryGetValue(entry, out var synced))
            synced.Unconfirmed = false;
    }

    public void Unregister(LocationCharacter entry)
    {
        syncedCharacters.Remove(entry);
    }

    public LocationCharacter FindById(Location location, string entryId)
    {
        if (string.IsNullOrEmpty(entryId)) return null;

        return location.GetCharacterList().FirstOrDefault(entry => GetEntryId(entry) == entryId);
    }

    public LocationCharacter FindByIdInSettlement(ref Location location, string entryId)
    {
        var settlementLocations = location._ownerComplex?.GetListOfLocations() ?? Enumerable.Empty<Location>();
        foreach (var candidate in settlementLocations.Prepend(location))
        {
            var entry = FindById(candidate, entryId);
            if (entry == null) continue;

            location = candidate;
            return entry;
        }
        return null;
    }

    public LocationCharacter Find(Location location, CharacterObject character)
    {
        var characterList = location.GetCharacterList();
        return characterList.FirstOrDefault(entry => entry.Character == character && IsSynced(entry))
            ?? characterList.FirstOrDefault(entry => entry.Character == character);
    }

    public bool TryRemoveMissionNpc(Location location, string entryId)
    {
        var entry = FindByIdInSettlement(ref location, entryId);
        if (entry == null) return false;

        // Not RemoveLocationCharacter: the server prefix would broadcast this removal again, with the mission notify.
        location._characterList.Remove(entry);
        Unregister(entry);

        messageBroker.Publish(location,
            new LocationCharacterRemoved(location, entry.Character, entryId, agentAlreadyRemoved: true));
        return true;
    }

    public void RecordRemoved(string entryId) => removedEntryIds.Add(entryId);

    public bool WasRemoved(string entryId) => removedEntryIds.Contains(entryId);
}
