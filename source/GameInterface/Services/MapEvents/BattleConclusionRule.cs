using GameInterface.Services.MapEvents.Extensions;
using System;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Server outcome of a menu click that ends a battle as a win for the player's side.</summary>
public enum BattleConclusionDecision
{
    /// <summary>The battle is over or the party is not on a side that may end it. No reply is sent.</summary>
    Ignore,
    /// <summary>The battle has to go on. The player is told.</summary>
    Deny,
    /// <summary>The server can conclude the battle.</summary>
    Conclude
}

public enum BattleConclusionDeniedReason
{
    EnemyCanFight,
    /// <summary>A mission or simulation owns the battle.</summary>
    BattleUnderway,
    /// <summary>The click was allowed, but the server could not write the win.</summary>
    WinNotWritten
}

/// <summary>What every menu click has to pass that ends a battle as a win for the player's side.</summary>
public interface IBattleConclusionRule
{
    /// <summary>
    /// Decides on the server whether the party's click can end the battle. <paramref name="canEnemyFight"/> is only asked for
    /// a party in an open battle. <paramref name="reason"/> only counts for <see cref="BattleConclusionDecision.Deny"/>.
    /// </summary>
    BattleConclusionDecision Evaluate(
        MapEvent mapEvent, string mapEventId, PartyBase party, Func<bool> canEnemyFight, out BattleConclusionDeniedReason reason);
}

/// <inheritdoc cref="IBattleConclusionRule"/>
public class BattleConclusionRule : IBattleConclusionRule
{
    private readonly IBattleMissionClaim missionClaim;

    public BattleConclusionRule(IBattleMissionClaim missionClaim)
    {
        this.missionClaim = missionClaim;
    }

    public BattleConclusionDecision Evaluate(
        MapEvent mapEvent, string mapEventId, PartyBase party, Func<bool> canEnemyFight, out BattleConclusionDeniedReason reason)
    {
        reason = default;
        if (!mapEvent.IsOpen() || party.MapEvent != mapEvent) return BattleConclusionDecision.Ignore;

        if (canEnemyFight())
        {
            reason = BattleConclusionDeniedReason.EnemyCanFight;
            return BattleConclusionDecision.Deny;
        }

        if (missionClaim.IsClaimed(mapEventId))
        {
            reason = BattleConclusionDeniedReason.BattleUnderway;
            return BattleConclusionDecision.Deny;
        }

        return BattleConclusionDecision.Conclude;
    }
}
