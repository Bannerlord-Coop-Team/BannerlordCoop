using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Participation;

/// <summary>[Client] What this client knows about "Capture the enemy.": its own open click and the battles won by one.</summary>
public interface ICaptureEnemyTracker
{
    /// <summary>The player clicked in this encounter, and the server has not answered yet.</summary>
    void StartWaiting(PlayerEncounter encounter);
    bool IsWaiting(PlayerEncounter encounter);

    /// <summary>Returns false when the encounter wasn't waiting.</summary>
    bool TryStopWaiting(PlayerEncounter encounter);

    /// <summary>
    /// The server is about to end this battle for a click. Read when the battle is destroyed here, so the winner's
    /// encounter stays open for the loot.
    /// </summary>
    void MarkEnemyCaptured(MapEvent mapEvent);
    bool IsEnemyCaptured(MapEvent mapEvent);
}

/// <inheritdoc cref="ICaptureEnemyTracker"/>
internal sealed class CaptureEnemyTracker : ICaptureEnemyTracker
{
    // Weak keys, so a mark never keeps a finished battle or a closed encounter alive.
    private readonly ConditionalWeakTable<PlayerEncounter, object> waitingEncounters = new();
    private readonly ConditionalWeakTable<MapEvent, object> capturedEnemyBattles = new();

    public void StartWaiting(PlayerEncounter encounter) => waitingEncounters.GetOrCreateValue(encounter);

    public bool IsWaiting(PlayerEncounter encounter) => waitingEncounters.TryGetValue(encounter, out _);

    public bool TryStopWaiting(PlayerEncounter encounter) => waitingEncounters.Remove(encounter);

    public void MarkEnemyCaptured(MapEvent mapEvent) => capturedEnemyBattles.GetOrCreateValue(mapEvent);

    public bool IsEnemyCaptured(MapEvent mapEvent) => capturedEnemyBattles.TryGetValue(mapEvent, out _);
}
