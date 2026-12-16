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
    private static readonly ConditionalWeakTable<LocationCharacter, string> syncedCharacters = new();
    // Rebuilt puppet entries that no server add or snapshot row has matched yet.
    private static readonly ConditionalWeakTable<LocationCharacter, object> unconfirmed = new();
    private static long nextEntryId;

    /// <summary>The server assigns an entry id on the first add or snapshot. Heroes already have their own id.</summary>
    internal static void AssignEntryId(LocationCharacter entry)
    {
        if (entry.Character.IsHero) return;

        // Adds an id only when the entry has none, so later snapshots reuse it.
        syncedCharacters.GetValue(entry, _ => (++nextEntryId).ToString());
    }

    internal static string GetEntryId(LocationCharacter entry) =>
        syncedCharacters.TryGetValue(entry, out var id) ? id : null;

    internal static LocationCharacter FindById(Location location, string entryId)
    {
        if (string.IsNullOrEmpty(entryId)) return null;

        return location.GetCharacterList().FirstOrDefault(entry => GetEntryId(entry) == entryId);
    }

    public static void Register(LocationCharacter locationCharacter, string entryId)
    {
        if (locationCharacter == null) return;

        syncedCharacters.Remove(locationCharacter);
        syncedCharacters.Add(locationCharacter, entryId);
    }

    /// <summary>Registers a rebuilt puppet entry that an older snapshot must not remove.</summary>
    internal static void RegisterUnconfirmed(LocationCharacter entry, string entryId)
    {
        Register(entry, entryId);
        unconfirmed.Remove(entry);
        unconfirmed.Add(entry, null);
    }

    internal static bool IsUnconfirmed(LocationCharacter entry) => unconfirmed.TryGetValue(entry, out _);

    internal static void Confirm(LocationCharacter entry) => unconfirmed.Remove(entry);

    public static void Unregister(LocationCharacter locationCharacter)
    {
        if (locationCharacter == null) return;

        syncedCharacters.Remove(locationCharacter);
        unconfirmed.Remove(locationCharacter);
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
