using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssueQuest;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// Runs the owner's ending with the Game Host on the server. The board game is played on the owner's client only,
/// so the server takes their word for who won and checks the rest itself.
/// </summary>
internal class RuralNotableInnAndOutFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<RuralNotableInnAndOutFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        var branch = (RuralNotableInnAndOutBranch)proof;
        if (!(quest is Quest deedQuest) || !Enum.IsDefined(typeof(RuralNotableInnAndOutBranch), branch))
        {
            return false;
        }

        if (!CanRun(deedQuest, branch))
        {
            return true;
        }

        switch (branch)
        {
            case RuralNotableInnAndOutBranch.PaidGameHost:
                deedQuest.PlayerPaid1000QuestSuccess();
                break;
            case RuralNotableInnAndOutBranch.WonBoardGame:
                deedQuest.PlayerWonTheBoardGame();
                break;
            case RuralNotableInnAndOutBranch.LostBoardGame:
                deedQuest.PlayerFailAfterBoardGame();
                break;
        }

        return true;
    }

    private static bool CanRun(Quest quest, RuralNotableInnAndOutBranch branch)
    {
        if (!quest.IsOngoing)
        {
            Logger.Warning("{quest} is no longer running, so {branch} is refused", quest.StringId, branch);
            return false;
        }

        if (Hero.MainHero.PartyBelongedTo?.CurrentSettlement != quest._targetSettlement)
        {
            Logger.Warning("The owner of {quest} is not in the Game Host's town, so {branch} is refused", quest.StringId, branch);
            return false;
        }

        // The dialog checks the gold on the owner's client, and it can change before the request gets here
        if (branch == RuralNotableInnAndOutBranch.PaidGameHost && Hero.MainHero.Gold < RuralNotableInnAndOutStake.Amount)
        {
            Logger.Warning("The owner of {quest} cannot pay the Game Host, so {branch} is refused", quest.StringId, branch);
            return false;
        }

        return true;
    }
}
