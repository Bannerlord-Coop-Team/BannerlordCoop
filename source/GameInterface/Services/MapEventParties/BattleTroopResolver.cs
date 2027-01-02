using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEventParties;

/// <summary>Matches hits and casualties to the same soldier in the server's battle roster.</summary>
public interface IBattleTroopResolver
{
    FlattenedTroopRosterElement? Find(FlattenedTroopRoster roster, CharacterObject troop, int seed);
}

/// <inheritdoc cref="IBattleTroopResolver"/>
internal class BattleTroopResolver : IBattleTroopResolver
{
    public FlattenedTroopRosterElement? Find(FlattenedTroopRoster roster, CharacterObject troop, int seed)
    {
        if (roster == null) return null;

        // A projectile can land after its shooter dies. Keep his hit off a survivor's xp.
        if (roster._elementDictionary.TryGetValue(new UniqueTroopDescriptor(seed), out var soldier) && soldier.Troop == troop)
            return soldier;

        // Battle setup can replace the spawn seeds. Hero.IsWounded can change ahead of the roster.
        FlattenedTroopRosterElement? routed = null;
        FlattenedTroopRosterElement? fallback = null;
        foreach (var element in roster)
        {
            if (element.Troop != troop) continue;
            if (element.State == RosterTroopState.Active) return element;
            if (element.State == RosterTroopState.Routed) routed ??= element;
            fallback ??= element;
        }

        return routed ?? fallback;
    }
}
