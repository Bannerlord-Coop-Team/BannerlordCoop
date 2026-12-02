using Common.Util;
using GameInterface.Services.BattleWreckages.Data;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Services.TroopRosters.Interfaces;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using WreckageLeaveReason = TaleWorlds.CampaignSystem.CampaignBehaviors.BattleWreckageCampaignBehavior.WreckageLeaveReason;

namespace GameInterface.Services.BattleWreckages.Interfaces;

public interface IBattleWreckageMenuInterface : IGameAbstraction
{
    /// <summary>[Client] The end of vanilla BattleWreckage.CreateWreckage, which never runs on a client.</summary>
    void AddWreckageToMap(BattleWreckage battleWreckage);

    /// <summary>[Client] Opens the wreckage menu with the server's investigation time.</summary>
    void OpenWreckageEncounter(BattleWreckage battleWreckage, bool isInterrupted, CampaignTime requiredInvestigationDuration);

    /// <summary>[Client] Tells the player another player is investigating the wreckage.</summary>
    void ShowWreckageEncounterDenied();

    /// <summary>[Client] Local half of vanilla LeaveWreckageEncounter.</summary>
    void CloseWreckageEncounter(WreckageLeaveReason reason);

    /// <summary>[Client] Loads the server's roll and opens the loot screens.</summary>
    void ShowWreckageInvestigationResults(
        TroopRosterData lootedTroops,
        IEnumerable<ItemRosterElement> lootedItems,
        IEnumerable<TextObject> consequenceExplanations,
        int lootedGoldAmount,
        Settlement foundHideout);

    /// <summary>[Client] Opens the recover troops decision with the server's troop count and rescue time.</summary>
    void ShowRecoverTroopsDecision(int recoverTroopCount, CampaignTime requiredInvestigationDuration);
}

public class BattleWreckageMenuInterface : IBattleWreckageMenuInterface
{
    private readonly ITroopRosterInterface troopRosterInterface;

    public BattleWreckageMenuInterface(ITroopRosterInterface troopRosterInterface)
    {
        this.troopRosterInterface = troopRosterInterface;
    }

    public void AddWreckageToMap(BattleWreckage battleWreckage)
    {
        using (new AllowedThread())
        {
            Campaign.Current.CampaignObjectManager.AddWreckage(battleWreckage);
            CampaignEventDispatcher.Instance.OnMapInteractableCreated(battleWreckage);
            LogEntry.AddLogEntry(new WreckageCreatedLogEntry(battleWreckage));
        }
    }

    public void OpenWreckageEncounter(BattleWreckage battleWreckage, bool isInterrupted, CampaignTime requiredInvestigationDuration)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();

        // Vanilla works out a resume from the kept wreckage, so the server's answer is loaded into it first,
        // along with the remaining time the resume menu shows
        behavior._encounteredBattleWreckage = isInterrupted ? battleWreckage : null;
        behavior._requiredInvestigationDuration = requiredInvestigationDuration;

        behavior.SetCurrentEncounteredBattleWreckage(battleWreckage);

        // A new investigation rolls its own duration in vanilla, and the server's is the one its interrupt math uses
        behavior._requiredInvestigationDuration = requiredInvestigationDuration;
    }

    public void ShowWreckageEncounterDenied()
    {
        InformationManager.DisplayMessage(new InformationMessage(GameTexts.FindText("str_coop_battle_wreckage_in_use").ToString()));
    }

    public void CloseWreckageEncounter(WreckageLeaveReason reason)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();

        // The server already did the world half. LeaveWithoutInvestigation has no world case in vanilla,
        // and the time left PlayerInterrupted works out is replaced by the server's on the next open
        var localReason = BattleWreckageEncounter.IsKeptAfterLeave(reason)
            ? WreckageLeaveReason.PlayerInterrupted
            : WreckageLeaveReason.LeaveWithoutInvestigation;

        using (new AllowedThread())
        {
            behavior.LeaveWreckageEncounter(localReason);
        }
    }

    public void ShowWreckageInvestigationResults(
        TroopRosterData lootedTroops,
        IEnumerable<ItemRosterElement> lootedItems,
        IEnumerable<TextObject> consequenceExplanations,
        int lootedGoldAmount,
        Settlement foundHideout)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();

        // The rest of vanilla GainGoldConsequence's hideout reveal, IsVisible is synced and the spotted notification is relayed
        if (foundHideout != null)
        {
            Campaign.Current.VisualTrackerManager.RegisterObject(foundHideout);
        }

        using (new AllowedThread())
        {
            troopRosterInterface.UpdateWithData(behavior._lootedTroops, lootedTroops, mainHero: null);

            behavior._lootedItems.Clear();
            behavior._lootedItems.Add(lootedItems);
        }

        behavior._consequenceExplanations.Clear();
        behavior._consequenceExplanations.AddRange(consequenceExplanations);

        // The server already paid the gold and GiveGoldAction doesn't run on clients, so vanilla only shows the message
        behavior._lootedGoldAmount = lootedGoldAmount;

        // Same as the end of vanilla SelectWreckageConsequences. The results are loaded first, so the connection menu's init opens
        // the troops screen, then the items screen, then the results menu as it reopens, and its placeholder text never shows
        GameMenu.SwitchToMenu(BattleWreckageCampaignBehavior.BattleWreckageResultsConnectionMenuId);
    }

    public void ShowRecoverTroopsDecision(int recoverTroopCount, CampaignTime requiredInvestigationDuration)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<BattleWreckageCampaignBehavior>();

        // Vanilla's wreckage menu reads the override id to resume an interrupted recovery
        behavior._currentOverriddenConsequenceId = BattleWreckageCampaignBehavior.RecoverTroopsConsequenceId;
        behavior._recoverTroopCountsToAdd = recoverTroopCount;
        behavior._requiredInvestigationDuration = requiredInvestigationDuration;

        GameMenu.SwitchToMenu(BattleWreckageCampaignBehavior.MenuIdRecoverTroopsDecision);
    }
}
