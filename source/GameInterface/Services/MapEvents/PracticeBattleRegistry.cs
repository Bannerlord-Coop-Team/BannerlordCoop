using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

/// <summary>The battles two players agreed to fight as practice, on this instance. The practice rules look up a
/// battle here.</summary>
internal interface IPracticeBattleRegistry
{
    /// <summary>Marks a resolved map event as a practice battle.</summary>
    void Mark(MapEvent mapEvent);

    /// <summary>Whether the map event is a practice battle; false for null, outside any encounter.</summary>
    bool IsPractice(MapEvent mapEvent);
}

/// <inheritdoc cref="IPracticeBattleRegistry"/>
internal sealed class PracticeBattleRegistry : IPracticeBattleRegistry
{
    private static readonly object Marker = new();

    // Weak keys, so a finished battle leaves the registry with its map event.
    private readonly ConditionalWeakTable<MapEvent, object> practiceBattles = new();

    public void Mark(MapEvent mapEvent) => practiceBattles.GetValue(mapEvent, _ => Marker);

    public bool IsPractice(MapEvent mapEvent) => mapEvent != null && practiceBattles.TryGetValue(mapEvent, out _);
}

/// <summary>The practice check for code that can't take the registry as a dependency, such as Harmony patches.</summary>
internal static class PracticeBattles
{
    /// <summary>Whether the map event is a practice battle; false for null, or when no registry can be resolved.</summary>
    internal static bool IsPracticeBattle(MapEvent mapEvent)
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattles) && practiceBattles.IsPractice(mapEvent);
}
