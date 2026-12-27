using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Stances;

/// <summary>Whether two sides are enemies.</summary>
internal interface IFactionHostility
{
    /// <summary>Whether the factions of the two parties are at war.</summary>
    bool AreHostile(PartyBase party1, PartyBase party2);

    /// <summary>Whether the two factions are at war. A war that only one of them lists counts too.</summary>
    bool AreHostile(IFaction faction1, IFaction faction2);

    /// <summary>The party's kingdom, or its clan when it has none.</summary>
    IFaction GetMapFaction(PartyBase party);
}

/// <summary>The statics are for barterables, which the game creates without our container.</summary>
/// <inheritdoc cref="IFactionHostility"/>
internal sealed class FactionHostility : IFactionHostility
{
    bool IFactionHostility.AreHostile(PartyBase party1, PartyBase party2) => FactionHostility.AreHostile(party1, party2);
    bool IFactionHostility.AreHostile(IFaction faction1, IFaction faction2) => FactionHostility.AreHostile(faction1, faction2);
    IFaction IFactionHostility.GetMapFaction(PartyBase party) => FactionHostility.GetMapFaction(party);

    /// <inheritdoc cref="IFactionHostility.AreHostile(PartyBase, PartyBase)"/>
    public static bool AreHostile(PartyBase party1, PartyBase party2)
        => AreHostile(GetMapFaction(party1), GetMapFaction(party2));

    /// <inheritdoc cref="IFactionHostility.AreHostile(IFaction, IFaction)"/>
    public static bool AreHostile(IFaction faction1, IFaction faction2)
    {
        if (faction1 == null || faction2 == null || faction1 == faction2)
            return false;

        return FactionManager.IsAtWarAgainstFaction(faction1, faction2) ||
               ListsWar(faction1, faction2) ||
               ListsWar(faction2, faction1);
    }

    /// <inheritdoc cref="IFactionHostility.GetMapFaction"/>
    public static IFaction GetMapFaction(PartyBase party)
        => party?.MapFaction?.MapFaction ?? party?.MapFaction;

    private static bool ListsWar(IFaction faction, IFaction otherFaction)
        => faction.FactionsAtWarWith?.Contains(otherFaction) == true;
}
