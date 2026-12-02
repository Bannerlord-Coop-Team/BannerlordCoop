using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace GameInterface.Services.BattleWreckages.Data;

/// <summary>
/// What one consequence roll found: the results, or recover troops, which the player decides on before the next roll
/// </summary>
public class WreckageInvestigationOutcome
{
    private WreckageInvestigationOutcome()
    {
    }

    public bool IsRecoverTroopsDecision { get; private set; }
    public string OverriddenConsequenceId { get; private set; }
    public int RecoverTroopCount { get; private set; }
    public CampaignTime RequiredInvestigationDuration { get; private set; }

    public TroopRoster LootedTroops { get; private set; }
    public ItemRoster LootedItems { get; private set; }
    public List<TextObject> ConsequenceExplanations { get; private set; }
    public int LootedGoldAmount { get; private set; }
    // Null unless the roll revealed a hideout
    public Settlement FoundHideout { get; private set; }

    public static WreckageInvestigationOutcome RecoverTroopsDecision(
        string overriddenConsequenceId,
        int recoverTroopCount,
        CampaignTime requiredInvestigationDuration)
    {
        return new WreckageInvestigationOutcome
        {
            IsRecoverTroopsDecision = true,
            OverriddenConsequenceId = overriddenConsequenceId,
            RecoverTroopCount = recoverTroopCount,
            RequiredInvestigationDuration = requiredInvestigationDuration,
        };
    }

    public static WreckageInvestigationOutcome Results(
        TroopRoster lootedTroops,
        ItemRoster lootedItems,
        List<TextObject> consequenceExplanations,
        int lootedGoldAmount,
        Settlement foundHideout)
    {
        return new WreckageInvestigationOutcome
        {
            LootedTroops = lootedTroops,
            LootedItems = lootedItems,
            ConsequenceExplanations = consequenceExplanations,
            LootedGoldAmount = lootedGoldAmount,
            FoundHideout = foundHideout,
        };
    }
}
