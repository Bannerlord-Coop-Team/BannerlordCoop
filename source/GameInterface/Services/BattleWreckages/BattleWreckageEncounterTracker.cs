using GameInterface.Services.BattleWreckages.Data;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

namespace GameInterface.Services.BattleWreckages;

public interface IBattleWreckageEncounterTracker : IGameAbstraction
{
    IReadOnlyList<BattleWreckageEncounter> Encounters { get; }

    void AddEncounter(BattleWreckageEncounter encounter);

    bool TryGetEncounter(Hero hero, out BattleWreckageEncounter encounter);

    bool RemoveEncounter(Hero hero);

    /// <summary>
    /// Whether any player's encounter holds the wreckage, interrupted ones included.
    /// </summary>
    bool IsHeld(BattleWreckage battleWreckage);

    /// <summary>
    /// The encounters at the wreckage other than the given hero's.
    /// </summary>
    IReadOnlyList<BattleWreckageEncounter> GetHolders(BattleWreckage battleWreckage, Hero except);

    /// <summary>
    /// Encounters whose last interrupt is older than vanilla's expiry window, resumed or not, like vanilla's hourly check.
    /// </summary>
    IReadOnlyList<BattleWreckageEncounter> GetExpiredEncounters(CampaignTime now);
}

public class BattleWreckageEncounterTracker : IBattleWreckageEncounterTracker
{
    private readonly Dictionary<Hero, BattleWreckageEncounter> encounters = new Dictionary<Hero, BattleWreckageEncounter>();

    // A copy, so callers can remove encounters while looping over it
    public IReadOnlyList<BattleWreckageEncounter> Encounters => encounters.Values.ToList();

    public void AddEncounter(BattleWreckageEncounter encounter)
    {
        encounters[encounter.Hero] = encounter;
    }

    public bool TryGetEncounter(Hero hero, out BattleWreckageEncounter encounter)
    {
        return encounters.TryGetValue(hero, out encounter);
    }

    public bool RemoveEncounter(Hero hero)
    {
        return encounters.Remove(hero);
    }

    public bool IsHeld(BattleWreckage battleWreckage)
    {
        return encounters.Values.Any(encounter => encounter.BattleWreckage == battleWreckage);
    }

    public IReadOnlyList<BattleWreckageEncounter> GetHolders(BattleWreckage battleWreckage, Hero except)
    {
        return encounters.Values
            .Where(encounter => encounter.BattleWreckage == battleWreckage && encounter.Hero != except)
            .ToList();
    }

    public IReadOnlyList<BattleWreckageEncounter> GetExpiredEncounters(CampaignTime now)
    {
        // A zero LastInteractionTime means the encounter was never interrupted
        return encounters.Values
            .Where(encounter => encounter.LastInteractionTime != CampaignTime.Zero &&
                (now - encounter.LastInteractionTime).ToHours > BattleWreckageCampaignBehavior.InterruptedSnapshotExpiryAsHours)
            .ToList();
    }
}
