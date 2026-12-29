using GameInterface.Services.MobileParties.Extensions;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

public static class MapEventExtensions
{
    internal static bool MadePeaceDuringBattle(this MapEvent battle, IFaction first, IFaction second)
    {
        if (first == null || second == null || first == second || first.IsAtWarWith(second)) return false;

        var peace = first.GetStanceWith(second).PeaceDeclarationDate;
        return peace > CampaignTime.Zero && peace >= battle.BattleStartTime;
    }

    public static bool ContainsPlayerParty(this MapEvent mapEvent)
    {
        if (mapEvent?.InvolvedParties is null) return false;

        // Prevent any parties from joining a player battle
        return mapEvent.InvolvedParties.Any(party => party?.MobileParty?.IsPlayerParty() == true);
    }
}
