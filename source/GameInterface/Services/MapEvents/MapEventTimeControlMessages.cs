using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// User-facing notices for the map-event fast-forward lock. Shared by the server
/// (host display) and the client time handler so the wording stays consistent.
/// Unrendered, so the message handler renders them on the game thread.
/// </summary>
public static class MapEventTimeControlMessages
{
    public static TextObject FastForwardDisabled =>
        new TextObject("{=str_coop_mapevent_fast_forward_disabled}A player is in a Map Event. " +
            "The game can no longer be fast forwarded.");

    public static TextObject FastForwardEnabled =>
        new TextObject("{=str_coop_mapevent_fast_forward_enabled}No more players are in map events. " +
            "The game can now be fast forwarded.");

    /// <summary>The notice for a change in the fast-forward lock, or null when it didn't change.</summary>
    public static TextObject ForLockChange(bool wasBlocked, bool isBlocked)
    {
        if (isBlocked == wasBlocked) return null;

        return isBlocked ? FastForwardDisabled : FastForwardEnabled;
    }

    public static TextObject FastForwardBlocked(int playersInMapEvent)
        => new TextObject("{=str_coop_mapevent_fast_forward_blocked}{PLAYER_COUNT} player(s) are in a map event. " +
                "The game cannot be fast forwarded")
            .SetTextVariable("PLAYER_COUNT", playersInMapEvent);
}
