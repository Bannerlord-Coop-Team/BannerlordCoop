using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>The server's answer to a click on "Capture the enemy.".</summary>
public interface ICaptureEnemyRule
{
    /// <summary>Decides on the server's own rosters whether the party can end the battle by capturing the enemy.</summary>
    BattleConclusionDecision Evaluate(MapEvent mapEvent, string mapEventId, PartyBase party, out BattleConclusionDeniedReason reason);
}

/// <inheritdoc cref="ICaptureEnemyRule"/>
public class CaptureEnemyRule : ICaptureEnemyRule
{
    private readonly IBattleConclusionRule conclusionRule;

    public CaptureEnemyRule(IBattleConclusionRule conclusionRule)
    {
        this.conclusionRule = conclusionRule;
    }

    public BattleConclusionDecision Evaluate(
        MapEvent mapEvent, string mapEventId, PartyBase party, out BattleConclusionDeniedReason reason) =>
        conclusionRule.Evaluate(mapEvent, mapEventId, party,
            canEnemyFight: () => party.MapEventSide.OtherSide.Parties.Any(enemy => CanFight(enemy.Party)), out reason);

    // The opposite of what vanilla's EncounterCaptureEnemyCondition asks of every enemy party.
    private static bool CanFight(PartyBase party)
    {
        if (party.IsSettlement) return true;

        return party.NumberOfHealthyMembers > 0 && !party.MobileParty.IsInRaftState;
    }
}
