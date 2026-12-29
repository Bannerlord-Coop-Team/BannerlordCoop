using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon;

/// <summary>Keep the owner's progress in the saved vanilla quest and run its endings in the owner's scope.</summary>
internal sealed class ProdigalSonFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<ProdigalSonFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest rescue) return false;

        switch ((ProdigalSonBranch)proof)
        {
            case ProdigalSonBranch.TalkedToLeader:
                rescue._playerTalkedToTargetHero = true;
                break;
            case ProdigalSonBranch.TriedPersuasion:
                rescue._playerTriedToPersuade = true;
                break;
            case ProdigalSonBranch.WonFight:
                // The son still has to reach the owner and finish his conversation.
                rescue._isHouseFightFinished = true;
                break;
            case ProdigalSonBranch.FreedSon:
                if (rescue._isHouseFightFinished) rescue.FinishQuestSuccess1();
                else Logger.Warning("The owner of {quest} has not defeated the thugs", quest.StringId);
                break;
            case ProdigalSonBranch.Persuaded:
                if (rescue._playerTriedToPersuade) rescue.FinishQuestSuccess3();
                else Logger.Warning("The owner of {quest} has not tried persuasion", quest.StringId);
                break;
            case ProdigalSonBranch.PaidDebt:
                if (Hero.MainHero.Gold >= rescue.DebtWithInterest) rescue.FinishQuestSuccess4();
                else Logger.Warning("The owner of {quest} cannot pay the debt", quest.StringId);
                break;
            case ProdigalSonBranch.LostFight:
                rescue.FinishQuestFail2();
                break;
            default:
                return false;
        }
        return true;
    }
}
