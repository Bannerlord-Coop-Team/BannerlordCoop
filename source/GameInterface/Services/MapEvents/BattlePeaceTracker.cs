using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

public interface IBattlePeaceTracker
{
    void RecordPeace(IFaction first, IFaction second);
    bool MadePeace(MapEvent battle, IFaction first, IFaction second);
}

/// <summary>Remembers peace until the battle resolves, even if the last player leaves before the result arrives.</summary>
internal sealed class BattlePeaceTracker : IBattlePeaceTracker
{
    private readonly ConditionalWeakTable<MapEvent, HashSet<(IFaction, IFaction)>> factions = new();
    private readonly IStalledMapEventResolver resolver;

    public BattlePeaceTracker(IStalledMapEventResolver resolver)
    {
        this.resolver = resolver;
    }

    public void RecordPeace(IFaction first, IFaction second)
    {
        var manager = Campaign.Current?.MapEventManager;
        if (manager == null) return;

        foreach (var battle in manager.GetMapEventsBetweenFactions(first, second))
        {
            // Only land battles are covered here. War Sails ship capture after peace is still unsupported.
            if (!battle.IsFieldBattle || battle.IsNavalMapEvent || battle.IsFinalized || !resolver.IsBattleModeBusy(battle))
                continue;

            var pairs = factions.GetOrCreateValue(battle);
            pairs.Add((first, second));
            pairs.Add((second, first));
        }
    }

    public bool MadePeace(MapEvent battle, IFaction first, IFaction second) =>
        factions.TryGetValue(battle, out var pairs) && pairs.Contains((first, second)) && !first.IsAtWarWith(second);
}
