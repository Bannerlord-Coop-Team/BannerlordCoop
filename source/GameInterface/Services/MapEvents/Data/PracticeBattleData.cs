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
    /// <summary>The battle's StringId. After a restart, a later battle can get the same one.</summary>
    public string BattleId { get; }
    /// <summary>
    /// The campaign time of this record. The session file and the campaign save can be from different moments, so on a load
    /// it shows whether the record was made during the battle that is in the campaign.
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
