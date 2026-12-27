using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

/// <summary>The battles two players agreed to fight as practice, on this instance. The practice rules look up a
/// battle here.</summary>
public interface IPracticeBattleRegistry
{
    /// <summary>Marks a resolved map event as a practice battle.</summary>
    void Mark(MapEvent mapEvent);

    /// <summary>Whether the map event is a practice battle; false for null, outside any encounter.</summary>
    bool IsPractice(MapEvent mapEvent);

    /// <summary>Whether the army's leader is in a practice battle. Nobody merges into the army then.</summary>
    bool IsLeaderInPractice(Army army);
}

/// <inheritdoc cref="IPracticeBattleRegistry"/>
internal sealed class PracticeBattleRegistry : IPracticeBattleRegistry
{
    private static readonly object Marker = new();

    // Weak keys, so a finished battle leaves the registry with its map event.
    private readonly ConditionalWeakTable<MapEvent, object> practiceBattles = new();

    public void Mark(MapEvent mapEvent) => practiceBattles.GetValue(mapEvent, _ => Marker);

    public bool IsPractice(MapEvent mapEvent) => mapEvent != null && practiceBattles.TryGetValue(mapEvent, out _);

    public bool IsLeaderInPractice(Army army) => IsPractice(army.LeaderParty?.MapEvent);
}

/// <summary>The practice checks for Harmony patches, which can't take the registry or the mission tracker as a dependency. All are
/// false when neither can be resolved.</summary>
internal static class PracticeBattles
{
    /// <inheritdoc cref="IPracticeMissionTracker.IsInPracticeMission"/>
    internal static bool IsInPracticeMission
        => ContainerProvider.TryResolve<IPracticeMissionTracker>(out var practiceMissionTracker) &&
           practiceMissionTracker.IsInPracticeMission;

    /// <inheritdoc cref="IPracticeBattleRegistry.IsPractice"/>
    internal static bool IsPractice(MapEvent mapEvent)
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattleRegistry) &&
           practiceBattleRegistry.IsPractice(mapEvent);

    /// <inheritdoc cref="IPracticeBattleRegistry.IsLeaderInPractice"/>
    internal static bool IsLeaderInPractice(Army army)
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattleRegistry) &&
           practiceBattleRegistry.IsLeaderInPractice(army);
}
