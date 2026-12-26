using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

/// <summary>The battles two players agreed to fight as practice, on this instance. The practice rules look up a
/// battle here.</summary>
public interface IPracticeBattleRegistry
{
    /// <summary>[Client] The id of the practice battle whose mission the player is in, or null. It stays set when the server
    /// ends the battle before the mission closes, and is set as well when the mark only comes after the mission opened.</summary>
    string PracticeMissionMapEventId { get; }

    /// <summary>[Client] Whether the player is in the mission of a practice battle.</summary>
    bool IsInPracticeMission { get; }

    /// <summary>Marks a resolved map event as a practice battle.</summary>
    void Mark(MapEvent mapEvent);

    /// <summary>Whether the map event is a practice battle; false for null, outside any encounter.</summary>
    bool IsPractice(MapEvent mapEvent);

    /// <summary>Whether the army's leader is in a practice battle. Nobody merges into the army then.</summary>
    bool IsLeaderInPractice(Army army);

    /// <summary>[Client] Remembers the battle whose mission the player opened.</summary>
    void EnterMission(string mapEventId, MapEvent mapEvent);

    /// <summary>[Client] Forgets the battle once its mission closed; does nothing for any other battle.</summary>
    void LeaveMission(string mapEventId);
}

/// <inheritdoc cref="IPracticeBattleRegistry"/>
internal sealed class PracticeBattleRegistry : IPracticeBattleRegistry
{
    private static readonly object Marker = new();

    // Weak keys, so a finished battle leaves the registry with its map event.
    private readonly ConditionalWeakTable<MapEvent, object> practiceBattles = new();

    // Both, because the battle's id can't be looked up any more once the server ended it.
    private string missionMapEventId;
    private MapEvent missionBattle;

    public string PracticeMissionMapEventId
        => missionMapEventId == BattleSpawnGate.ActiveMapEventId && IsPractice(missionBattle) ? missionMapEventId : null;

    public bool IsInPracticeMission => PracticeMissionMapEventId != null;

    public void Mark(MapEvent mapEvent) => practiceBattles.GetValue(mapEvent, _ => Marker);

    public bool IsPractice(MapEvent mapEvent) => mapEvent != null && practiceBattles.TryGetValue(mapEvent, out _);

    public bool IsLeaderInPractice(Army army) => IsPractice(army.LeaderParty?.MapEvent);

    public void EnterMission(string mapEventId, MapEvent mapEvent)
    {
        missionMapEventId = mapEventId;
        missionBattle = mapEvent;
    }

    public void LeaveMission(string mapEventId)
    {
        if (missionMapEventId != mapEventId) return;

        missionMapEventId = null;
        missionBattle = null;
    }
}

/// <summary>The practice checks for Harmony patches, which can't take the registry as a dependency. All are false when no
/// registry can be resolved.</summary>
internal static class PracticeBattles
{
    /// <inheritdoc cref="IPracticeBattleRegistry.IsInPracticeMission"/>
    internal static bool IsInPracticeMission
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattleRegistry) &&
           practiceBattleRegistry.IsInPracticeMission;

    /// <inheritdoc cref="IPracticeBattleRegistry.IsPractice"/>
    internal static bool IsPractice(MapEvent mapEvent)
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattleRegistry) &&
           practiceBattleRegistry.IsPractice(mapEvent);

    /// <inheritdoc cref="IPracticeBattleRegistry.IsLeaderInPractice"/>
    internal static bool IsLeaderInPractice(Army army)
        => ContainerProvider.TryResolve<IPracticeBattleRegistry>(out var practiceBattleRegistry) &&
           practiceBattleRegistry.IsLeaderInPractice(army);
}
