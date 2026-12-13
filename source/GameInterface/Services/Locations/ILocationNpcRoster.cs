using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>Removes one server-owned NPC by its roster identity, never by template.</summary>
public interface ILocationNpcRoster : IGameAbstraction
{
    bool TryRemoveMissionNpc(Location location, string entryId, out LocationCharacter entry);
}
