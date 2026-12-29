using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Participation;

/// <summary>Private battles where the owner's script controls participation and the return from the mission.</summary>
internal interface IScriptedBattleTracker
{
    void Mark(MapEvent battle);
    bool Contains(MapEvent battle);
}

/// <inheritdoc/>
internal sealed class ScriptedBattleTracker : IScriptedBattleTracker
{
    // DestroyGraph can run before the owner's encounter cleanup. Keep the mark for the lifetime of the event.
    private readonly ConditionalWeakTable<MapEvent, object> battles = new();

    public void Mark(MapEvent battle) => battles.GetOrCreateValue(battle);

    public bool Contains(MapEvent battle) => battle != null && battles.TryGetValue(battle, out _);
}
