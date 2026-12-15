using Common.Messaging;
using GameInterface.Services.Locations.Messages;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>
/// Gives each synced NPC a stable entry id, since entries can share a template and shift on removal.
/// Server: the ids issued at an entry's first send; heroes get none. Client: entries received from
/// the server (null id for heroes) and puppet entries rebuilt with a server id. Local ambience is never
/// registered.
/// </summary>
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

    /// <summary>
    /// Finds a roster entry for the given character template, preferring synced entries so that a
    /// broadcast removal never consumes a locally generated ambient entry of the same template.
    /// Falls back to any matching unregistered entry, such as a hero or an NPC not yet sent on the server.
    /// </summary>
    LocationCharacter Find(Location location, CharacterObject character);

    /// <summary>Removes one server NPC by entry id and publishes the confirmed removal.</summary>
    bool TryRemoveMissionNpc(Location location, string entryId);
}

/// <inheritdoc cref="ILocationNpcRoster"/>
internal sealed class LocationNpcRoster : ILocationNpcRoster
{
    private readonly IMessageBroker messageBroker;
    private readonly ConditionalWeakTable<LocationCharacter, string> syncedCharacters = new();
    // Rebuilt puppet entries that no server add or snapshot row has matched yet.
    private readonly ConditionalWeakTable<LocationCharacter, object> unconfirmed = new();
    private long nextEntryId;

    public LocationNpcRoster(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public string AssignEntryId(LocationCharacter entry)
    {
        if (entry.Character.IsHero) return null;

        // Adds an id only when the entry has none, so later snapshots reuse it.
        return syncedCharacters.GetValue(entry, _ => (++nextEntryId).ToString());
    }

    public string GetEntryId(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out var id) ? id : null;

    public bool IsSynced(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out _);

    public void Register(LocationCharacter entry, string entryId)
    {
        syncedCharacters.Remove(entry);
        syncedCharacters.Add(entry, entryId);
    }

    public void RegisterUnconfirmed(LocationCharacter entry, string entryId)
    {
        Register(entry, entryId);
        unconfirmed.Remove(entry);
        unconfirmed.Add(entry, null);
    }

    public bool IsUnconfirmed(LocationCharacter entry) => unconfirmed.TryGetValue(entry, out _);

    public void Confirm(LocationCharacter entry) => unconfirmed.Remove(entry);

    public void Unregister(LocationCharacter entry)
    {
        syncedCharacters.Remove(entry);
        unconfirmed.Remove(entry);
    }

    public LocationCharacter FindById(Location location, string entryId)
    {
        if (string.IsNullOrEmpty(entryId)) return null;

        return location.GetCharacterList().FirstOrDefault(entry => GetEntryId(entry) == entryId);
    }

    public LocationCharacter Find(Location location, CharacterObject character)
    {
        var characterList = location.GetCharacterList();
        if (characterList == null) return null;

        return characterList.FirstOrDefault(entry => entry.Character == character && IsSynced(entry))
            ?? characterList.FirstOrDefault(entry => entry.Character == character);
    }

    public bool TryRemoveMissionNpc(Location location, string entryId)
    {
        var entry = FindById(location, entryId);
        if (entry == null) return false;

        // Not RemoveLocationCharacter: the server prefix would also broadcast a template-only removal.
        location._characterList.Remove(entry);
        Unregister(entry);

        messageBroker.Publish(location,
            new LocationCharacterRemoved(location, entry.Character, entryId, agentAlreadyRemoved: true));
        return true;
    }
}
