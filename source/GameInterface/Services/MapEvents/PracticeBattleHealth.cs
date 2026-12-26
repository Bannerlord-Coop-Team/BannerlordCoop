using Common.Logging;
using Common.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.MapEvents.Data;
using Serilog;
using System.Collections.Generic;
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

    /// <summary>Drops every record.</summary>
    void ForgetAll();

    /// <summary>Whether the party is still to get its health back.</summary>
    bool HasRecord(PartyBase party);
}

/// <inheritdoc cref="IPracticeBattleHealth"/>
internal sealed class PracticeBattleHealth : IPracticeBattleHealth
{
    private static readonly ILogger Logger = LogManager.GetLogger<PracticeBattleHealth>();

    private readonly ICoopSessionProvider sessionProvider;

    public PracticeBattleHealth(ICoopSessionProvider sessionProvider)
    {
        this.sessionProvider = sessionProvider;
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
        if (!TryGetRecord(party, out var health)) return;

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

        // Last, so a restore that failed can run again.
        Records.Remove(party.MobileParty.StringId);
    }

    public void Forget(PartyBase party)
    {
        if (party.MobileParty != null) Records.Remove(party.MobileParty.StringId);
    }

    public void ForgetAll() => Records.Clear();

    public bool HasRecord(PartyBase party) => TryGetRecord(party, out _);

    private bool TryGetRecord(PartyBase party, out PartyHealthData health)
    {
        health = null;
        var partyId = party.MobileParty?.StringId;
        if (partyId == null || !Records.TryGetValue(partyId, out health)) return false;
        if (health != null) return true;

        Logger.Warning("The session file holds an empty practice battle health record for party {PartyId}, skipping it", partyId);
        Records.Remove(partyId);
        return false;
    }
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
