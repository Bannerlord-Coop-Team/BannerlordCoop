using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// Why an encounter option is refused while a mission or a simulation has the battle. Used by the greyed option and by
/// the answer to a click the server refused. Unrendered, so each caller renders on the game thread.
/// </summary>
internal static class BattleModeTexts
{
    public static TextObject BattleUnderway => new TextObject("{=str_coop_encounter_battle_underway}A battle is already underway.");
    public static TextObject SimulationUnderway => new TextObject("{=str_coop_encounter_simulation_underway}A battle simulation is already underway.");
}
