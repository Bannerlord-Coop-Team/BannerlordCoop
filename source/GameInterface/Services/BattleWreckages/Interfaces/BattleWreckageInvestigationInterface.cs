using GameInterface.Services.BattleWreckages.Data;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.BattleWreckages.Interfaces;

public interface IBattleWreckageInvestigationInterface : IGameAbstraction
{
    /// <summary>[Server] Vanilla's investigation time for the hero's party at the wreckage.</summary>
    CampaignTime GetInvestigationDuration(BattleWreckage battleWreckage, Hero hero);

    /// <summary>[Server] Runs vanilla's consequence roll for the encounter.</summary>
    WreckageInvestigationOutcome RollConsequences(BattleWreckageEncounter encounter);
}

public class BattleWreckageInvestigationInterface : IBattleWreckageInvestigationInterface
{
    public CampaignTime GetInvestigationDuration(BattleWreckage battleWreckage, Hero hero)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();

        using (new BattleWreckageEncounterScope(behavior, hero, battleWreckage))
        {
            return CampaignTime.Hours(behavior.GetWreckageInvestigationDuration(isInterruptedWreckage: false).ResultNumber);
        }
    }

    public WreckageInvestigationOutcome RollConsequences(BattleWreckageEncounter encounter)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();

        using (new BattleWreckageEncounterScope(behavior, encounter))
        {
            // Vanilla GainGoldConsequence can reveal one of these and pin it, which on the server pins it on the server's own map
            var hiddenHideouts = Hideout.All.Where(hideout => !hideout.Settlement.IsVisible).ToList();

            behavior.SelectWreckageConsequences();

            // Recover troops is the only consequence that returns before selecting any, so the player decides on it first
            if (behavior._selectedConsequences.Count == 0)
            {
                return WreckageInvestigationOutcome.RecoverTroopsDecision(
                    behavior._currentOverriddenConsequenceId,
                    behavior._recoverTroopCountsToAdd,
                    behavior._requiredInvestigationDuration);
            }

            // A hideout hidden before the roll and visible after it is the one the roll revealed, which the client pins
            var foundHideout = hiddenHideouts.FirstOrDefault(hideout => hideout.Settlement.IsVisible)?.Settlement;

            return WreckageInvestigationOutcome.Results(
                behavior._lootedTroops,
                behavior._lootedItems,
                behavior._consequenceExplanations,
                behavior._lootedGoldAmount,
                foundHideout);
        }
    }
}
