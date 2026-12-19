using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>
/// Gives each synced NPC a stable entry id, since entries can share a template and shift on removal.
/// Server: the ids issued at an entry's first send; heroes get none. Client: entries received from
/// the server (null id for heroes) and puppet entries rebuilt with an entry id. Local ambience is never registered.
/// </summary>
internal static class SyncedLocationCharacters
{
    private static readonly ConditionalWeakTable<LocationCharacter, SyncedEntry> syncedCharacters = new();
    private static long nextEntryId;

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

    /// <summary>The server assigns an entry id on the first add or snapshot. Heroes already have their own id.</summary>
    internal static void AssignEntryId(LocationCharacter entry)
    {
        if (entry.Character.IsHero) return;

        // Adds an id only when the entry has none, so later snapshots reuse it.
        syncedCharacters.GetValue(entry, _ => new SyncedEntry((++nextEntryId).ToString(), unconfirmed: false));
    }

    internal static string GetEntryId(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out var synced) ? synced.EntryId : null;

    internal static LocationCharacter FindById(Location location, string entryId)
    {
        if (string.IsNullOrEmpty(entryId)) return null;

        return location.GetCharacterList().FirstOrDefault(entry => GetEntryId(entry) == entryId);
    }

    public static void Register(LocationCharacter locationCharacter, string entryId)
    {
        if (locationCharacter == null) return;

        syncedCharacters.Remove(locationCharacter);
        syncedCharacters.Add(locationCharacter, new SyncedEntry(entryId, unconfirmed: false));
    }

    /// <summary>Registers a rebuilt puppet entry that an older snapshot must not remove.</summary>
    internal static void RegisterUnconfirmed(LocationCharacter entry, string entryId)
    {
        syncedCharacters.Remove(entry);
        syncedCharacters.Add(entry, new SyncedEntry(entryId, unconfirmed: true));
    }

    internal static bool IsUnconfirmed(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out var synced) && synced.Unconfirmed;

    internal static void Confirm(LocationCharacter entry)
    {
        if (syncedCharacters.TryGetValue(entry, out var synced))
            synced.Unconfirmed = false;
    }

    public static void Unregister(LocationCharacter locationCharacter)
    {
        if (locationCharacter == null) return;

        syncedCharacters.Remove(locationCharacter);
    }

    public static bool IsSynced(LocationCharacter locationCharacter)
    {
        return locationCharacter != null && syncedCharacters.TryGetValue(locationCharacter, out _);
    }

    /// <summary>
    /// Finds a roster entry for the given character template, preferring synced entries so that a
    /// broadcast removal never consumes a locally generated ambient entry of the same template.
    /// Falls back to any matching unregistered entry, such as a hero or an NPC not yet sent on the server.
    /// </summary>
    public static LocationCharacter Find(Location location, CharacterObject character)
    {
        var characterList = location?.GetCharacterList();
        if (characterList == null) return null;

        return characterList.FirstOrDefault(entry => entry.Character == character && IsSynced(entry))
            ?? characterList.FirstOrDefault(entry => entry.Character == character);
    }
}
