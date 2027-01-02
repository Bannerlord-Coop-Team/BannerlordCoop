using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon;

/// <summary>Run the chosen ending as the owner and check the debt against the current balance.</summary>
internal sealed class ProdigalSonFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<ProdigalSonFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest rescue) return false;

        switch ((ProdigalSonBranch)proof)
        {
            case ProdigalSonBranch.FreedSon:
                rescue.FinishQuestSuccess1();
                break;
            case ProdigalSonBranch.Persuaded:
                rescue.FinishQuestSuccess3();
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
