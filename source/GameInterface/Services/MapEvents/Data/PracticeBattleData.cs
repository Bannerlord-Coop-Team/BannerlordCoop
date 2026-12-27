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

/// <summary>One party's hit points by hero StringId and wounded counts by troop StringId, and which battle it is from.</summary>
public class PartyHealthData
{
    /// <summary>
    /// The battle's StringId. With the start it tells the battle apart from others in a campaign save that is from another
    /// moment than this record. The id alone can repeat after a restart, and the start while the campaign time stands still.
    /// </summary>
    public string BattleId { get; }
    public long BattleStartTicks { get; }
    public Dictionary<string, int> HeroHitPoints { get; }
    public Dictionary<string, int> WoundedTroops { get; }

    public PartyHealthData(string battleId, long battleStartTicks, Dictionary<string, int> heroHitPoints, Dictionary<string, int> woundedTroops)
    {
        BattleId = battleId;
        BattleStartTicks = battleStartTicks;
        HeroHitPoints = heroHitPoints;
        WoundedTroops = woundedTroops;
    }
}
