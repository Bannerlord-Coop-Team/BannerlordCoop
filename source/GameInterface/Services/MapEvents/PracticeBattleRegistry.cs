using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

/// <summary>The battles two players agreed to fight as practice, on this instance. The practice rules look up a
/// battle here.</summary>
public interface IPracticeBattleRegistry
{
    /// <summary>[Client] Whether the player is in the mission of a practice battle. It stays true when the server ends the
    /// battle before the mission closes, and turns true when the mark only comes after the mission opened.</summary>
    bool IsInPracticeMission { get; }

    /// <summary>Marks a resolved map event as a practice battle.</summary>
    void Mark(MapEvent mapEvent);

    /// <summary>Whether the map event is a practice battle; false for null, outside any encounter.</summary>
    bool IsPractice(MapEvent mapEvent);

    /// <summary>[Client] Remembers the battle whose mission the player opened.</summary>
    void EnterMission(MapEvent mapEvent);
}

/// <inheritdoc cref="IPracticeBattleRegistry"/>
internal sealed class PracticeBattleRegistry : IPracticeBattleRegistry
{
    private static readonly object Marker = new();

    // Weak keys, so a finished battle leaves the registry with its map event.
    private readonly ConditionalWeakTable<MapEvent, object> practiceBattles = new();

    // The battle itself, because its id is gone once the server ended it.
    private MapEvent missionBattle;

    public bool IsInPracticeMission => BattleSpawnGate.IsCoopBattleActive && IsPractice(missionBattle);

    public void Mark(MapEvent mapEvent) => practiceBattles.GetValue(mapEvent, _ => Marker);

    public bool IsPractice(MapEvent mapEvent) => mapEvent != null && practiceBattles.TryGetValue(mapEvent, out _);

    public void EnterMission(MapEvent mapEvent) => missionBattle = mapEvent;
}

/// <summary>The practice checks for Harmony patches, which can't take the registry as a dependency. Both are false when no
/// registry can be resolved.</summary>
internal static class PracticeBattles
{
    /// <inheritdoc cref="IPracticeBattleRegistry.IsInPracticeMission"/>
    internal static bool IsInPracticeMission
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattles) && practiceBattles.IsInPracticeMission;

    /// <inheritdoc cref="IPracticeBattleRegistry.IsPractice"/>
    internal static bool IsPractice(MapEvent mapEvent)
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattles) && practiceBattles.IsPractice(mapEvent);
}
