using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.Missions;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Server outcome of a "Capture the enemy." click.</summary>
public enum CaptureEnemyDecision
{
    /// <summary>The battle is over or the party is not in it. The encounter closes with the battle, so no reply is sent.</summary>
    Ignore,
    /// <summary>An enemy party can still fight.</summary>
    EnemyCanFight,
    /// <summary>A mission or simulation owns the battle, or a player is still in its mission.</summary>
    BattleUnderway,
    /// <summary>The server can conclude the battle as a win for the party's side.</summary>
    Conclude
}

public interface ICaptureEnemyRule
{
    /// <summary>Decides on the server's own rosters whether the party can end the battle by capturing the enemy.</summary>
    CaptureEnemyDecision Evaluate(MapEvent mapEvent, string mapEventId, PartyBase party);
}

/// <inheritdoc cref="ICaptureEnemyRule"/>
public class CaptureEnemyRule : ICaptureEnemyRule
{
    private readonly IMissionMembershipRegistry missionMembership;

    // Missions are server only, so the client container has no membership registry.
    public CaptureEnemyRule(IMissionMembershipRegistry missionMembership = null)
    {
        this.missionMembership = missionMembership;
    }

    public CaptureEnemyDecision Evaluate(MapEvent mapEvent, string mapEventId, PartyBase party)
    {
        if (!mapEvent.IsOpen() || party.MapEvent != mapEvent) return CaptureEnemyDecision.Ignore;
        if (party.MapEventSide.OtherSide.Parties.Any(enemy => CanFight(enemy.Party))) return CaptureEnemyDecision.EnemyCanFight;
        // The claim covers a teammate who is still loading. Membership covers one who got in while a simulation held the
        // claim: cancelling the simulation releases it, and nothing claims the battle again for them.
        if (ServerBattleModeArbiter.IsClaimed(mapEventId) || missionMembership?.IsInstanceOccupied(mapEventId) == true)
            return CaptureEnemyDecision.BattleUnderway;

        return CaptureEnemyDecision.Conclude;
    }

    // The opposite of what vanilla's EncounterCaptureEnemyCondition asks of every enemy party.
    private static bool CanFight(PartyBase party)
    {
        if (party.IsSettlement) return true;

        return party.NumberOfHealthyMembers > 0 && !party.MobileParty.IsInRaftState;
    }
}
