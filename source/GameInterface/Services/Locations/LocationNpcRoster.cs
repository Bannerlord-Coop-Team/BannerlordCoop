using Coop.Api.Messaging;
using GameInterface.Services.Locations.Messages;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>Gives each synced NPC a stable entry id, since entries can share a template and shift on removal.
/// The server assigns ids when it first adds or snapshots an entry; heroes get none. Clients register received entries, heroes
/// with a null id, and rebuilt puppet entries. Local ambience is never registered.</summary>
public interface ILocationNpcRoster : IGameAbstraction
{
    /// <summary>The server assigns an entry id on the first add or snapshot. Heroes already have their own id.</summary>
    string AssignEntryId(LocationCharacter entry);
    string GetEntryId(LocationCharacter entry);
    bool IsSynced(LocationCharacter entry);

    /// <summary>Registers an entry the server added or listed, and forgets its id if only a local clear recorded it.</summary>
    void Register(LocationCharacter entry, string entryId);

    /// <summary>Registers a rebuilt puppet entry that an older snapshot must not remove.</summary>
    void RegisterUnconfirmed(LocationCharacter entry, string entryId);
    bool IsUnconfirmed(LocationCharacter entry);

    /// <summary>Confirms an entry the server added or listed, and forgets its id if only a local clear recorded it.</summary>
    void Confirm(LocationCharacter entry);

    void Unregister(LocationCharacter entry);
    LocationCharacter FindById(Location location, string entryId);

    /// <summary>Finds an entry for the template, preferring synced ones, so a broadcast removal takes a local
    /// ambient entry only when no synced one matches. Falls back to the first match, such as a hero or an NPC without an id.</summary>
    LocationCharacter Find(Location location, CharacterObject character);

    /// <summary>Removes one server NPC by entry id and publishes the confirmed removal.</summary>
    bool TryRemoveMissionNpc(Location location, string entryId);

    /// <summary>Remembers an entry id that a server removal or clear named, so a late puppet record cannot bring that NPC
    /// back. Ignores a missing id.</summary>
    void RecordRemoved(string entryId);

    /// <summary>Remembers an entry id that a clear found in this machine's own list. A local passage move can leave the
    /// server's NPC in another location, so Register and Confirm forget this id, while a server removal or clear stays
    /// recorded. Ignores a missing id.</summary>
    void RecordLocallyCleared(string entryId);
    bool WasRemoved(string entryId);
}

/// <inheritdoc cref="ILocationNpcRoster"/>
internal sealed class LocationNpcRoster : ILocationNpcRoster
{
    private readonly IMessageBroker messageBroker;
    private readonly ConditionalWeakTable<LocationCharacter, SyncedEntry> syncedCharacters = new();
    // Ids a server removal or clear named. The server issues ids from a counter, so these ids are never issued again.
    private readonly HashSet<string> removedEntryIds = new();
    // Ids a clear found in this machine's list; Register and Confirm forget them.
    private readonly HashSet<string> locallyClearedIds = new();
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
        // A temporary placement already has an id, even for a hero, to bind the requester's original entry.
        if (entry.Character.IsHero) return GetEntryId(entry);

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
        locallyClearedIds.Remove(entryId);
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
        {
            synced.Unconfirmed = false;
            locallyClearedIds.Remove(synced.EntryId);
        }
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

    public LocationCharacter Find(Location location, CharacterObject character)
    {
        var characterList = location.GetCharacterList();
        return characterList.FirstOrDefault(entry => entry.Character == character && IsSynced(entry))
            ?? characterList.FirstOrDefault(entry => entry.Character == character);
    }

    public bool TryRemoveMissionNpc(Location location, string entryId)
    {
        var entry = FindById(location, entryId);
        if (entry == null) return false;

        // Not RemoveLocationCharacter: the server prefix would broadcast this removal again, with the mission notify.
        location._characterList.Remove(entry);
        Unregister(entry);

        messageBroker.Publish(location,
            new LocationCharacterRemoved(location, entry.Character, entryId, agentAlreadyRemoved: true));
        return true;
    }

    public void RecordRemoved(string entryId)
    {
        if (!string.IsNullOrEmpty(entryId)) removedEntryIds.Add(entryId);
    }

    public void RecordLocallyCleared(string entryId)
    {
        if (!string.IsNullOrEmpty(entryId)) locallyClearedIds.Add(entryId);
    }

    public bool WasRemoved(string entryId) => removedEntryIds.Contains(entryId) || locallyClearedIds.Contains(entryId);
}
