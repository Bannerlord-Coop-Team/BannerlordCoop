using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Participation;

/// <summary>
/// [Client] Remembers the battles the server ended for "Capture the enemy.". The mark arrives just before the server
/// removes the battle and is read when it is destroyed here, so the winner's encounter stays open for the loot.
/// </summary>
public interface ICapturedBattleTracker
{
    void MarkCaptured(MapEvent mapEvent);
    bool IsCaptured(MapEvent mapEvent);
}

/// <inheritdoc cref="ICapturedBattleTracker"/>
internal sealed class CapturedBattleTracker : ICapturedBattleTracker
{
    // Weak keys, so a mark never keeps a finished battle alive.
    private readonly ConditionalWeakTable<MapEvent, object> capturedBattles = new();

    public void MarkCaptured(MapEvent mapEvent) => capturedBattles.GetOrCreateValue(mapEvent);

    public bool IsCaptured(MapEvent mapEvent) => capturedBattles.TryGetValue(mapEvent, out _);
}
