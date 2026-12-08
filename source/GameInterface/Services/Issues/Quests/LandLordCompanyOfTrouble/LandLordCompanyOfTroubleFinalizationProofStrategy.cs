using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordCompanyOfTroubleIssueBehavior.LandLordCompanyOfTroubleIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordCompanyOfTrouble;

internal class LandLordCompanyOfTroubleFinalizationProofStrategy : IFinalizationProofStrategy, IOwnerPartyRequiredFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandLordCompanyOfTroubleFinalizationProofStrategy>();

    private readonly ILandLordCompanyOfTroubleMercenaries mercenaries;

    public LandLordCompanyOfTroubleFinalizationProofStrategy(ILandLordCompanyOfTroubleMercenaries mercenaries)
    {
        this.mercenaries = mercenaries;
    }

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest companyQuest))
        {
            return false;
        }

        switch ((LandLordCompanyOfTroubleBranch)proof)
        {
            case LandLordCompanyOfTroubleBranch.SuccessBySellingCompany:
                SellCompany(companyQuest);
                return true;
            case LandLordCompanyOfTroubleBranch.FailByCompanyLeaving:
                LetCompanyLeave(companyQuest);
                return true;
            case LandLordCompanyOfTroubleBranch.CompanyTurnedHostile:
                TurnCompanyHostile(companyQuest);
                return true;
            case LandLordCompanyOfTroubleBranch.FoodStolen:
                StealFood(companyQuest);
                return true;
            default:
                return false;
        }
    }

    private static void SellCompany(Quest quest)
    {
        quest.UpdateCompanyTroopCount();
        if (!CanTakeMercenariesFromParty(quest, "sell"))
        {
            return;
        }

        // Vanilla's persuasion price, which the owner's client set from its own count
        quest._demandGold = 1000 + (quest._companyTroopCount * 150);
        quest.persuasion_complete_with_company_of_trouble_on_consequence();
    }

    // Vanilla's CompanyLeftQuestFail without its GameMenu.ExitToLast, which the owner's client already ran
    private void LetCompanyLeave(Quest quest)
    {
        quest.UpdateCompanyTroopCount();
        MobileParty.MainParty.MemberRoster.AddToCounts(quest._troubleCharacterObject, -quest._companyTroopCount);
        FailAsCompanyLeft(quest);
    }

    internal void FailAsCompanyLeft(Quest quest)
    {
        quest.RelationshipChangeWithQuestGiver = -2;
        quest.AddLog(quest.QuestFailCompanyLeft);
        quest.CompleteQuestWithFail();
    }

    // Vanilla's CreateCompanyEnemyParty. Its _battleWillStart is only read by the client's menu, so the server sends the company after the owner on the map instead
    private static void TurnCompanyHostile(Quest quest)
    {
        quest.UpdateCompanyTroopCount();
        if (!CanTakeMercenariesFromParty(quest, "turn hostile"))
        {
            return;
        }

        quest.CreateCompanyEnemyParty();

        SetPartyAiAction.GetActionForEngagingParty(quest._companyOfTroubleParty, MobileParty.MainParty, MobileParty.NavigationType.Default, isFromPort: false);
        quest._companyOfTroubleParty.Ai.SetDoNotMakeNewDecisions(true);
    }

    private static bool CanTakeMercenariesFromParty(Quest quest, string action)
    {
        if (quest._companyOfTroubleParty != null)
        {
            Logger.Warning("The mercenaries of {quest} already turned hostile", quest.StringId);
            return false;
        }

        if (quest._companyTroopCount == 0)
        {
            Logger.Warning("The owner of {quest} has no mercenaries left to {action}", quest.StringId, action);
            return false;
        }

        return true;
    }

    // Vanilla's TryToStealItemFromPlayer without its pop-ups, which the owner's client already showed
    private void StealFood(Quest quest)
    {
        if (!mercenaries.MainPartyHasMercenaries(quest))
        {
            Logger.Warning("The owner of {quest} has no mercenaries left to steal food", quest.StringId);
            return;
        }

        var roster = MobileParty.MainParty.ItemRoster;

        for (int i = 0; i < roster.Count; i++)
        {
            var element = roster[i];
            var item = element.EquipmentElement.Item;

            if (!element.IsEmpty && item.IsFood)
            {
                roster.AddToCounts(item, -1);
                quest._thieveryCount++;
                return;
            }
        }

        Logger.Warning("The owner of {quest} has no food left to steal", quest.StringId);
    }
}
