using Common.Logging;
using Common.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.MapEvents.Data;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Gives every party that leaves a practice battle the health it joined with.</summary>
internal interface IPracticeBattleHealth
{
    /// <summary>Records the health a party joins a practice battle with.</summary>
    void Remember(PartyBase party);

    /// <summary>Takes back the wounds a party got since it was recorded; does nothing for a party without a record. A failure is
    /// only logged, so the party still leaves its battle.</summary>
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

        try
        {
            GiveBack(party.MemberRoster, health);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not give party {PartyId} back its health from before the practice battle", party.MobileParty.StringId);
        }

        // Also after a failure: on a later load the record would undo the wounds of an ordinary battle.
        Forget(party);
    }

    private static void GiveBack(TroopRoster roster, PartyHealthData health)
    {
        // A removal under an allowed thread would keep these changes from the clients.
        using var patchesLive = AllowedThread.Suspend();
        for (var index = 0; index < roster.Count; index++)
        {
            var troop = roster.GetCharacterAtIndex(index);
            if (troop.IsHero)
                GiveBackHero(troop.HeroObject, health);
            else
                GiveBackTroop(roster, index, health);
        }

        // On a load the sync patches, which count the wounded again after such a change, are not active yet.
        roster.InitializeCachedData();
    }

    private static void GiveBackHero(Hero hero, PartyHealthData health)
    {
        if (!hero.IsAlive || !health.HeroHitPoints.TryGetValue(hero.StringId, out var hitPoints)) return;
        if (hero.HitPoints < hitPoints) hero.HitPoints = hitPoints;
    }

    private static void GiveBackTroop(TroopRoster roster, int index, PartyHealthData health)
    {
        if (!health.WoundedTroops.TryGetValue(roster.GetCharacterAtIndex(index).StringId, out var wounded)) return;
        // The game throws on the negative count of a damaged session file, which would keep the party in its battle.
        if (wounded >= 0 && roster.GetElementWoundedNumber(index) > wounded) roster.SetElementWoundedNumber(index, wounded);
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
