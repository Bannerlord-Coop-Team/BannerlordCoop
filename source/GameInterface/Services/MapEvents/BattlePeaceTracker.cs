using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.Messages.Leave;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

public interface IBattlePeaceTracker
{
    void RecordPeace(IFaction first, IFaction second);
    bool HasPeace(MapEvent battle);
    bool MadePeace(MapEvent battle, IFaction first, IFaction second);
}

/// <summary>Remembers peace until the battle resolves, even if the last player leaves before the result arrives.</summary>
internal sealed class BattlePeaceTracker : IBattlePeaceTracker, IDisposable
{
    private readonly ConditionalWeakTable<MapEvent, HashSet<(IFaction, IFaction)>> factions = new();
    private readonly IStalledMapEventResolver resolver;
    private readonly IMessageBroker broker;

    public BattlePeaceTracker(IStalledMapEventResolver resolver, IMessageBroker broker)
    {
        this.resolver = resolver;
        this.broker = broker;
        broker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
    }

    public void Dispose() => broker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);

    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload) => factions.Remove(payload.What.MapEvent);

    public void RecordPeace(IFaction first, IFaction second)
    {
        var manager = Campaign.Current?.MapEventManager;
        if (manager == null) return;

        foreach (var battle in manager.GetMapEventsBetweenFactions(first, second))
        {
            if (!battle.IsFieldBattle || battle.IsNavalMapEvent || battle.IsFinalized || !resolver.HasOccupiedBattleMission(battle))
                continue;

            var pairs = factions.GetOrCreateValue(battle);
            pairs.Add((first, second));
            pairs.Add((second, first));
        }
    }

    public bool HasPeace(MapEvent battle) => factions.TryGetValue(battle, out _);

    public bool MadePeace(MapEvent battle, IFaction first, IFaction second) =>
        factions.TryGetValue(battle, out var pairs) && pairs.Contains((first, second)) && !first.IsAtWarWith(second);
}
