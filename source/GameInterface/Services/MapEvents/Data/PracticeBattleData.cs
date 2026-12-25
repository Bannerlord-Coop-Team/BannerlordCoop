using System.Collections.Generic;

namespace GameInterface.Services.MapEvents.Data;

/// <summary>
/// The health each party had when it joined a practice battle that is still running, by the party's StringId. It is saved
/// beside the campaign, so a server that loads a save made during a practice battle can give the health back.
/// </summary>
public class PracticeBattleData
{
    public Dictionary<string, PartyHealthData> PartyHealth { get; }

    public PracticeBattleData(Dictionary<string, PartyHealthData> partyHealth)
    {
        PartyHealth = partyHealth ?? new();
    }
}

/// <summary>One party's hit points by hero StringId and wounded counts by troop StringId.</summary>
public class PartyHealthData
{
    public Dictionary<string, int> HeroHitPoints { get; }
    public Dictionary<string, int> WoundedTroops { get; }

    public PartyHealthData(Dictionary<string, int> heroHitPoints, Dictionary<string, int> woundedTroops)
    {
        HeroHitPoints = heroHitPoints ?? new();
        WoundedTroops = woundedTroops ?? new();
    }
}
