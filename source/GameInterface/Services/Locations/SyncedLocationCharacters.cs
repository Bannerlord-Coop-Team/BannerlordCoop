using Common;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>Removes one server-owned NPC by its roster identity, never by template.</summary>
public interface ILocationNpcRoster : IGameAbstraction
{
    bool TryRemoveMissionNpc(Location location, string entryId, out LocationCharacter entry);
}

/// <summary>
/// Tracks server roster entries separately from local ambience. Each synced NPC has a stable
/// server id because several entries can share a template and roster positions change on removal.
/// </summary>
internal sealed class SyncedLocationCharacters : ILocationNpcRoster
{
    private static readonly ConditionalWeakTable<LocationCharacter, string> syncedCharacters = new();
    private static long nextEntryId;

    /// <summary>Only the server assigns NPC entry IDs. Clients only read them.</summary>
    internal static string GetOrAssignEntryId(LocationCharacter entry)
    {
        if (ModInformation.IsServer && !entry.Character.IsHero)
            return syncedCharacters.GetValue(entry, _ => (++nextEntryId).ToString());

        return syncedCharacters.TryGetValue(entry, out var id) ? id : null;
    }

    internal static LocationCharacter FindById(Location location, string entryId) =>
        string.IsNullOrEmpty(entryId) ? null : location.GetCharacterList()?.FirstOrDefault(entry =>
            syncedCharacters.TryGetValue(entry, out var id) && id == entryId);

    /// <summary>Removes exactly the requested server NPC. The caller publishes the mission-specific removal.</summary>
    public bool TryRemoveMissionNpc(Location location, string entryId, out LocationCharacter entry)
    {
        entry = FindById(location, entryId);
        // A crafted add can register a hero; never remove heroes through the mission NPC route.
        return entry?.Character?.IsHero == false && location._characterList.Remove(entry);
    }

    public static void Register(LocationCharacter locationCharacter, string entryId)
    {
        if (locationCharacter == null) return;

        syncedCharacters.Remove(locationCharacter);
        syncedCharacters.Add(locationCharacter, entryId);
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
    /// Falls back to any matching entry for untracked rosters.
    /// </summary>
    public static LocationCharacter Find(Location location, CharacterObject character)
    {
        var characterList = location?.GetCharacterList();
        if (characterList == null) return null;

        return characterList.FirstOrDefault(entry => entry.Character == character && IsSynced(entry))
            ?? characterList.FirstOrDefault(entry => entry.Character == character);
    }
}
