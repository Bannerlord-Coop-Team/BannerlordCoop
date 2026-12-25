using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers;

/// <summary>
/// Runs the owner's payment and headman choices on the server, as the owner. The server counts the delivered
/// prisoners itself, and vanilla's headman lines read the conversation hero, which the server does not have.
/// </summary>
internal class LandLordNeedsManualLaborersFinalizationProofStrategy : IFinalizationProofStrategy, IOwnerPartyRequiredFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandLordNeedsManualLaborersFinalizationProofStrategy>();

    private readonly ILandLordNeedsManualLaborersProgress progress;

    public LandLordNeedsManualLaborersFinalizationProofStrategy(ILandLordNeedsManualLaborersProgress progress)
    {
        this.progress = progress;
    }

    public bool TryRunBranch(QuestBase questBase, byte proof)
    {
        if (!(questBase is Quest quest)) return false;
        var branch = (LandLordNeedsManualLaborersBranch)proof;
        if (branch < LandLordNeedsManualLaborersBranch.Paid || branch > LandLordNeedsManualLaborersBranch.ProfitShared) return false;

        if (!quest.IsOngoing)
        {
            Logger.Warning("Skipping manual laborers branch {branch} for non-ongoing quest {quest}", branch, quest.StringId);
            return true;
        }

        // Vanilla's lines are spoken to the landowner or the headman, who stay in the village
        if (Hero.MainHero.PartyBelongedTo?.CurrentSettlement != quest.QuestGiver.CurrentSettlement)
        {
            Logger.Warning("Skipping manual laborers branch {branch} for {quest}: the owner is not at the village", branch, quest.StringId);
            progress.Send(quest);
            return true;
        }

        if (branch == LandLordNeedsManualLaborersBranch.Paid)
        {
            RunPaid(quest);
            return true;
        }

        RunCounterOffer(quest, branch);
        return true;
    }

    private void RunPaid(Quest quest)
    {
        // The conditions of vanilla's two payment lines
        if (quest._deliveredPrisonerCount < quest._requestedPrisonerCount && !quest._playerReachedMaximumAmount)
        {
            Logger.Warning("Skipping manual laborers payment for {quest}: {delivered} of {requested} prisoners delivered",
                quest.StringId, quest._deliveredPrisonerCount, quest._requestedPrisonerCount);
            progress.Send(quest);
            return;
        }

        quest.ApplyQuestSuccessConsequences();
        quest.CompleteQuestWithSuccess();
    }

    private void RunCounterOffer(Quest quest, LandLordNeedsManualLaborersBranch branch)
    {
        // The headman only makes the offer once, a second request comes from a stale dialog or a double click
        var headman = quest.QuestGiver.CurrentSettlement.Notables.FirstOrDefault(hero => hero.IsHeadman);
        if (!quest.IsQuestWithCounterOffer || headman == null || quest._counterOfferGiven)
        {
            Logger.Warning("Skipping manual laborers headman branch {branch} for {quest}: offer made {given}",
                branch, quest.StringId, quest._counterOfferGiven);
            progress.Send(quest);
            return;
        }

        quest._counterOfferGiven = true;
        switch (branch)
        {
            case LandLordNeedsManualLaborersBranch.CounterOfferAccepted:
                quest.QuestFailPlayerAcceptedCounterOffer();
                return;
            case LandLordNeedsManualLaborersBranch.CounterOfferRefused:
                // Vanilla's answer to "Mind your own business"
                ChangeRelationAction.ApplyPlayerRelation(headman, -3, true, true);
                break;
            case LandLordNeedsManualLaborersBranch.ProfitShared:
                // Vanilla's ShareTheProfit, the owner adds its log when this reaches them
                ChangeRelationAction.ApplyPlayerRelation(headman, 3, true, true);
                quest._shareProfit = true;
                break;
        }

        progress.Send(quest);
    }
}
