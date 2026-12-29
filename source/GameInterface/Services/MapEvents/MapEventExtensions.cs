using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MobileParties.Extensions;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

public static class MapEventExtensions
{
    // Queried by the map icon and encounter patches on every refresh.
    internal static bool IsPrivateBattle(this MapEvent battle) =>
        battle != null && ContainerProvider.TryGetContainer(out var scope) &&
        MapEventInitializationBarrierBinding.TryGet(scope, out var barrier) && barrier.IsPrivateBattle(battle);

    // Vanilla protects staged battles until a player joins.
    internal static bool IsStagedAiBattle(this MapEvent battle) =>
        battle != null && !battle.IsFinalized && battle.IsInvulnerable && !battle.ContainsPlayerParty();

    public static bool ContainsPlayerParty(this MapEvent mapEvent)
    {
        if (mapEvent?.InvolvedParties is null) return false;

        // Prevent any parties from joining a player battle
        return mapEvent.InvolvedParties.Any(party => party?.MobileParty?.IsPlayerParty() == true);
    }
}
