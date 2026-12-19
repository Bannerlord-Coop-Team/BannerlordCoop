using Common;
using Common.Logging;
using GameInterface.Configuration;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Heroes;

/// <summary>
/// Holds the age of offline players' heroes for <see cref="ModOptionsData.OfflineAging"/>, by moving their birthday
/// forward with the campaign.
/// </summary>
public interface IOfflineAging
{
    /// <summary>
    /// Counts one campaign hour for every hero held now, and moves a hero's birthday once it has a day owed or stops
    /// being held. Does nothing on a client.
    /// </summary>
    void OnHourlyTick();

    /// <summary>
    /// Moves every owed hour onto its hero's birthday now, so a save holds them and a restart loses none.
    /// </summary>
    void SettleOwedHours();
}

/// <inheritdoc cref="IOfflineAging"/>
public class OfflineAging : IOfflineAging
{
    private static readonly ILogger Logger = LogManager.GetLogger<OfflineAging>();

    private readonly IPlayerManager playerManager;
    private readonly IObjectManager objectManager;
    private readonly IModConfig modConfig;
    private readonly Dictionary<Hero, int> owedHours = new();

    public OfflineAging(IPlayerManager playerManager, IObjectManager objectManager, IModConfig modConfig)
    {
        this.playerManager = playerManager;
        this.objectManager = objectManager;
        this.modConfig = modConfig;
    }

    public void OnHourlyTick()
    {
        if (ModInformation.IsClient) return;

        // With the cycle off ages are frozen anyway, and turning it back on keeps every hero's age.
        if (CampaignOptions.IsLifeDeathCycleDisabled)
        {
            owedHours.Clear();
            return;
        }

        OfflineAgingScope scope = modConfig.Data.ModOptions?.OfflineAging ?? OfflineAgingScope.Off;
        ISet<Hero> held = scope == OfflineAgingScope.Off ? new HashSet<Hero>() : GetHeldHeroes(scope);

        // A hero no longer held, such as one whose player is back, gets the part-day owed now, not at the next full day.
        List<Hero> released = owedHours.Keys.Where(hero => !held.Contains(hero)).ToList();
        foreach (Hero hero in released)
        {
            MoveBirthDay(hero, owedHours[hero]);
            owedHours.Remove(hero);
        }

        foreach (Hero hero in held)
        {
            owedHours.TryGetValue(hero, out int hours);
            hours++;
            if (hours >= CampaignTime.HoursInDay)
            {
                MoveBirthDay(hero, hours);
                hours = 0;
            }
            owedHours[hero] = hours;
        }
    }

    public void SettleOwedHours()
    {
        foreach (KeyValuePair<Hero, int> owed in owedHours) MoveBirthDay(owed.Key, owed.Value);
        owedHours.Clear();
    }

    // The living heroes in an offline player's scope, less those an online player's scope also covers.
    private ISet<Hero> GetHeldHeroes(OfflineAgingScope scope)
    {
        var offline = new HashSet<Hero>();
        var online = new HashSet<Hero>();

        foreach (Player player in playerManager.Players)
        {
            if (!objectManager.TryGetObject(player.HeroId, out Hero hero)) continue;

            HashSet<Hero> side = playerManager.IsConnected(player) ? online : offline;
            side.UnionWith(GetHeroesInScope(hero, scope));
        }

        offline.ExceptWith(online);
        return offline;
    }

    private static IEnumerable<Hero> GetHeroesInScope(Hero hero, OfflineAgingScope scope)
    {
        var heroes = new HashSet<Hero> { hero };
        switch (scope)
        {
            case OfflineAgingScope.Family:
                if (hero.Spouse != null) heroes.Add(hero.Spouse);
                heroes.UnionWith(hero.Children);
                break;
            case OfflineAgingScope.Party:
                if (hero.PartyBelongedTo != null)
                    heroes.UnionWith(hero.PartyBelongedTo.MemberRoster.GetTroopRoster()
                        .Select(element => element.Character.HeroObject)
                        .Where(member => member != null));
                break;
            case OfflineAgingScope.Clan:
                if (hero.Clan != null)
                {
                    heroes.UnionWith(hero.Clan.Heroes);
                    heroes.UnionWith(hero.Clan.Companions);
                }
                break;
        }

        return heroes.Where(member => member.IsAlive);
    }

    // Hero.SetBirthDay runs with patches live, so the new birthday replicates to every client.
    private static void MoveBirthDay(Hero hero, int hours)
    {
        if (hours == 0 || !hero.IsAlive) return;

        hero.SetBirthDay(hero.BirthDay + CampaignTime.Hours(hours));
        Logger.Verbose("Held the age of {hero} for {hours} offline hours", hero.StringId, hours);
    }
}
