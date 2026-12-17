using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Finalizes a map event right away and says whether it worked.</summary>
public interface IServerMapEventFinalizer
{
    /// <summary>
    /// Finalizes <paramref name="mapEvent"/> on the game thread and closes every involved player's encounter, as a
    /// server-local finalize request does. Returns whether the map event is finalized afterwards.
    /// </summary>
    bool TryFinalize(MapEvent mapEvent);
}
