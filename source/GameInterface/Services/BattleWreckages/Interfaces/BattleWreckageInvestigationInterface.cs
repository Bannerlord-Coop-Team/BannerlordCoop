using Common.Logging;
using GameInterface.Services.BattleWreckages.Data;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.BattleWreckages.Interfaces;

public interface IBattleWreckageInvestigationInterface : IGameAbstraction
{
    /// <summary>[Server] Vanilla's investigation time for the hero's party at the wreckage.</summary>
    bool TryGetInvestigationDuration(BattleWreckage battleWreckage, Hero hero, out CampaignTime requiredInvestigationDuration);

    /// <summary>[Server] Runs vanilla's consequence roll for the encounter, null when the behavior is unavailable.</summary>
    WreckageInvestigationOutcome RollConsequences(BattleWreckageEncounter encounter);

    /// <summary>[Server] Whether a roll is running, whose menu switches the server has no menu for.</summary>
    bool IsRollingConsequences { get; }
}

public class BattleWreckageInvestigationInterface : IBattleWreckageInvestigationInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleWreckageInvestigationInterface>();

    public bool IsRollingConsequences { get; private set; }

    public bool TryGetInvestigationDuration(BattleWreckage battleWreckage, Hero hero, out CampaignTime requiredInvestigationDuration)
    {
        requiredInvestigationDuration = CampaignTime.Zero;
        if (!TryGetBattleWreckageBehavior(out var behavior)) return false;

        using (new BattleWreckageEncounterScope(behavior, hero, battleWreckage))
        {
            requiredInvestigationDuration = CampaignTime.Hours(behavior.GetWreckageInvestigationDuration(isInterruptedWreckage: false).ResultNumber);
        }

        return true;
    }

    public WreckageInvestigationOutcome RollConsequences(BattleWreckageEncounter encounter)
    {
        if (!TryGetBattleWreckageBehavior(out var behavior)) return null;

        using (new BattleWreckageEncounterScope(behavior, encounter))
        {
            // Vanilla GainGoldConsequence can reveal one of these and pin it, which on the server pins it on the server's own map
            var hiddenHideouts = Hideout.All.Where(hideout => !hideout.Settlement.IsVisible).ToList();

            IsRollingConsequences = true;
            try
            {
                behavior.SelectWreckageConsequences();
            }
            finally
            {
                IsRollingConsequences = false;
            }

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

    private bool TryGetBattleWreckageBehavior(out BattleWreckageCampaignBehavior battleWreckageBehavior)
    {
        battleWreckageBehavior = Campaign.Current?.GetCampaignBehavior<BattleWreckageCampaignBehavior>();
        if (battleWreckageBehavior != null) return true;

        Logger.Debug("Skipping battle wreckage investigation because the campaign behavior is unavailable");
        return false;
    }
}
