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
        PartyHealth = partyHealth;
    }
}

/// <summary>One party's hit points by hero StringId and wounded counts by troop StringId, from when it joined the battle.</summary>
public class PartyHealthData
{
    /// <summary>The battle's StringId.</summary>
    public string BattleId { get; }
    /// <summary>
    /// The campaign time of this record. After a save that broke off, the campaign can be older than the record. The party
    /// is then in another battle there, or in this one from an earlier visit.
    /// </summary>
    public long RecordedAtTicks { get; }
    public Dictionary<string, int> HeroHitPoints { get; }
    public Dictionary<string, int> WoundedTroops { get; }

    public PartyHealthData(string battleId, long recordedAtTicks, Dictionary<string, int> heroHitPoints, Dictionary<string, int> woundedTroops)
    {
        BattleId = battleId;
        RecordedAtTicks = recordedAtTicks;
        HeroHitPoints = heroHitPoints;
        WoundedTroops = woundedTroops;
    }
}
