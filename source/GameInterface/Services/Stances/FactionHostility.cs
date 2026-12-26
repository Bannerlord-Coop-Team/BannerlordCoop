using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Stances;

/// <summary>Whether two sides are enemies.</summary>
internal interface IFactionHostility
{
    /// <summary>Whether the factions of the two parties are at war.</summary>
    bool AreHostile(PartyBase party1, PartyBase party2);
}

/// <inheritdoc cref="IFactionHostility"/>
internal sealed class FactionHostility : IFactionHostility
{
    bool IFactionHostility.AreHostile(PartyBase party1, PartyBase party2) => AreHostile(party1, party2);

    /// <inheritdoc cref="IFactionHostility.AreHostile"/>
    public static bool AreHostile(PartyBase party1, PartyBase party2)
        => AreHostile(GetMapFaction(party1), GetMapFaction(party2));

    /// <summary>Whether the two factions are at war. A war that only one of them lists counts too.</summary>
    public static bool AreHostile(IFaction faction1, IFaction faction2)
    {
        if (faction1 == null || faction2 == null || faction1 == faction2)
            return false;

        return FactionManager.IsAtWarAgainstFaction(faction1, faction2) ||
               ListsWar(faction1, faction2) ||
               ListsWar(faction2, faction1);
    }

    /// <summary>The party's kingdom, or its clan when it has none.</summary>
    public static IFaction GetMapFaction(PartyBase party)
        => party?.MapFaction?.MapFaction ?? party?.MapFaction;

    private static bool ListsWar(IFaction faction, IFaction otherFaction)
        => faction.FactionsAtWarWith?.Contains(otherFaction) == true;
}
