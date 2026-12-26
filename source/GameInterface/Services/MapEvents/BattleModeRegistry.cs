using GameInterface.Services.MapEvents.Handlers;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// [Client] The single, server-authoritative record of how the local player's current battle is being resolved — a
/// live mission or an auto-resolve simulation. Set from the server's <see cref="Messages.Start.NetworkBattleModeSet"/>
/// broadcast (sent when <c>ServerBattleModeArbiter</c> claims or releases the event) and cleared when the mission is
/// abandoned or the event finalizes. The encounter-menu gate (<c>BattleModeEncounterOptionsPatch</c>) reads it to
/// grey out the wrong-mode options. Replaces the former pair of mission/simulation client flags;
/// <see cref="BattleSimulationReplay"/> keeps only its playback state now.
/// </summary>
/// <remarks>
/// The local player is in at most one battle at a time, so a single id suffices. Touched only on the game main thread.
/// </remarks>
internal interface IBattleModeRegistry
{
    /// <summary>Record the mode the server claimed for the given map event.</summary>
    void Begin(string id, BattleStartMode claimedMode);

    /// <summary>Clear the record (the battle has ended / the event finalized).</summary>
    void End();

    /// <summary>Clear the record only if it still belongs to the given map event.</summary>
    bool End(string id);

    /// <summary>True if a live mission owns the given map event.</summary>
    bool IsMission(string id);

    /// <summary>True if an auto-resolve simulation owns the given map event.</summary>
    bool IsSimulation(string id);
}

/// <inheritdoc cref="IBattleModeRegistry"/>
internal class BattleModeRegistry : IBattleModeRegistry
{
    /// <summary>Also shown when the server refuses "Capture the enemy." because a mission or a simulation owns the battle.</summary>
    internal static readonly TextObject MissionUnderwayText = new("{=str_coop_encounter_battle_underway}A battle is already underway.");
    internal static readonly TextObject SimulationUnderwayText = new("{=str_coop_encounter_simulation_underway}A battle simulation is already underway.");

    private string mapEventId;
    private BattleStartMode mode;

    public void Begin(string id, BattleStartMode claimedMode)
    {
        mapEventId = id;
        mode = claimedMode;
    }

    public void End() => mapEventId = null;

    public bool End(string id)
    {
        if (mapEventId != id) return false;

        mapEventId = null;
        return true;
    }

    public bool IsMission(string id) => mapEventId != null && mapEventId == id && mode == BattleStartMode.Mission;

    public bool IsSimulation(string id) => mapEventId != null && mapEventId == id && mode == BattleStartMode.Simulation;
}
