using GameInterface.Services.MapEvents.Extensions;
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
    /// <summary>A mission or simulation owns the battle.</summary>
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
    public CaptureEnemyDecision Evaluate(MapEvent mapEvent, string mapEventId, PartyBase party)
    {
        if (!mapEvent.IsOpen() || party.MapEvent != mapEvent) return CaptureEnemyDecision.Ignore;
        if (party.MapEventSide.OtherSide.Parties.Any(enemy => CanFight(enemy.Party))) return CaptureEnemyDecision.EnemyCanFight;
        // The mission's claim also covers a teammate who is still loading into it.
        if (ServerBattleModeArbiter.IsClaimed(mapEventId)) return CaptureEnemyDecision.BattleUnderway;

        return CaptureEnemyDecision.Conclude;
    }

    // The opposite of what vanilla's EncounterCaptureEnemyCondition asks of every enemy party.
    private static bool CanFight(PartyBase party)
    {
        if (party.IsSettlement) return true;

        return party.NumberOfHealthyMembers > 0 && !party.MobileParty.IsInRaftState;
    }
}
