using Common.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.MapEvents.Data;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Gives every party that leaves a practice battle the health it joined with.</summary>
internal interface IPracticeBattleHealth
{
    /// <summary>Records the health a party joins a practice battle with.</summary>
    void Remember(PartyBase party);

    /// <summary>Takes back the wounds a party got since it was recorded; does nothing for a party without a record.</summary>
    void GiveBack(PartyBase party);

    /// <summary>Drops the record of a party whose practice battle failed to start.</summary>
    void Forget(PartyBase party);

    /// <summary>Marks each loaded battle that holds a recorded party as practice again, because the save doesn't keep the mark.</summary>
    void MarkLoadedBattles();

    /// <summary>Gives every party that still has a record its health back.</summary>
    void GiveBackAll();
}

/// <inheritdoc cref="IPracticeBattleHealth"/>
internal sealed class PracticeBattleHealth : IPracticeBattleHealth
{
    private readonly ICoopSessionProvider sessionProvider;
    private readonly IPracticeBattleRegistry practiceBattles;

    public PracticeBattleHealth(ICoopSessionProvider sessionProvider, IPracticeBattleRegistry practiceBattles)
    {
        this.sessionProvider = sessionProvider;
        this.practiceBattles = practiceBattles;
    }

    // Read on each use, because every save and load puts a new session in the provider.
    private Dictionary<string, PartyHealthData> Records => sessionProvider.CoopSession.PracticeBattleData.PartyHealth;

    public void Remember(PartyBase party)
    {
        if (party.MobileParty == null) return;

        var health = new PartyHealthData(new(), new());
        foreach (var element in party.MemberRoster.GetTroopRoster())
        {
            if (element.Character.IsHero)
                health.HeroHitPoints[element.Character.HeroObject.StringId] = element.Character.HeroObject.HitPoints;
            else
                health.WoundedTroops[element.Character.StringId] = element.WoundedNumber;
        }

        Records[party.MobileParty.StringId] = health;
    }

    public void GiveBack(PartyBase party)
    {
        if (party.MobileParty == null || !Records.TryGetValue(party.MobileParty.StringId, out var health)) return;

        // A removal under an allowed thread would keep these changes from the clients.
        using var patchesLive = AllowedThread.Suspend();
        var roster = party.MemberRoster;
        for (var index = 0; index < roster.Count; index++)
        {
            var troop = roster.GetCharacterAtIndex(index);
            if (troop.IsHero)
            {
                var hero = troop.HeroObject;
                if (hero.IsAlive && health.HeroHitPoints.TryGetValue(hero.StringId, out var hitPoints) && hero.HitPoints < hitPoints)
                    hero.HitPoints = hitPoints;
            }
            else if (health.WoundedTroops.TryGetValue(troop.StringId, out var wounded) && roster.GetElementWoundedNumber(index) > wounded)
            {
                roster.SetElementWoundedNumber(index, wounded);
            }
        }

        // On a load the sync patches, which count the wounded again after such a change, are not active yet.
        roster.InitializeCachedData();

        // Last, so a failed restore keeps its record for the next load.
        Records.Remove(party.MobileParty.StringId);
    }

    public void Forget(PartyBase party)
    {
        if (party.MobileParty != null) Records.Remove(party.MobileParty.StringId);
    }

    public void MarkLoadedBattles()
    {
        foreach (var party in RecordedParties())
        {
            if (party.MapEvent != null)
                practiceBattles.Mark(party.MapEvent);
        }
    }

    public void GiveBackAll()
    {
        foreach (var party in RecordedParties())
            GiveBack(party);

        // What is left belongs to parties that no longer exist.
        Records.Clear();
    }

    private PartyBase[] RecordedParties() => Campaign.Current.CampaignObjectManager.MobileParties
        .Where(party => party?.StringId != null && Records.ContainsKey(party.StringId))
        .Select(party => party.Party)
        .ToArray();
}

/// <summary>The practice health for code that can't take it as a dependency, such as Harmony patches.</summary>
internal static class PracticeBattleHealthAccess
{
    internal static void Remember(PartyBase party)
    {
        if (ContainerProvider.TryResolve<IPracticeBattleHealth>(out var health)) health.Remember(party);
    }

    internal static void GiveBack(PartyBase party)
    {
        if (ContainerProvider.TryResolve<IPracticeBattleHealth>(out var health)) health.GiveBack(party);
    }
}
