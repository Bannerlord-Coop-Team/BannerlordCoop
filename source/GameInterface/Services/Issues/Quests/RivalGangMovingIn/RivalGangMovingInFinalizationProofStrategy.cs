using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.Core;
using Branch = GameInterface.Services.Issues.Quests.RivalGangMovingIn.RivalGangMovingInBranch;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Runs the owner's branch without the town menus or PlayerEncounter calls.</summary>
internal sealed class RivalGangMovingInFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<RivalGangMovingInFinalizationProofStrategy>();
    private readonly IRivalGangBattleService battles;

    public RivalGangMovingInFinalizationProofStrategy(IRivalGangBattleService battles) => this.battles = battles;

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest gang)) return false;
        if (!gang.IsOngoing) return true;
        var branch = (Branch)proof;
        switch (branch)
        {
            case Branch.StartFight:
                battles.Start(gang);
                break;
            case Branch.AbortFight:
                if (gang._isReadyToBeFinalized && !battles.AwaitingHandIn(gang)) battles.Abort(gang);
                break;
            case Branch.HandIn:
                if (battles.AwaitingHandIn(gang)) PayOwner(gang);
                else Logger.Warning("Skipped gang hand-in without a loyal win for {quest}", gang.StringId);
                break;
            default:
                return FinishFight(gang, branch);
        }

        return true;
    }

    private bool FinishFight(Quest quest, Branch branch)
    {
        var result = FightResult(branch);
        if (!result.HasValue) return false;
        var (state, betrayed) = result.Value;
        if (!battles.Finish(quest, state, betrayed))
        {
            Logger.Warning("Skipped {branch} without an active gang fight for {quest}", branch, quest.StringId);
            return true;
        }

        // The loyal win pays only when the owner speaks to the henchman.
        if (branch == Branch.LoyalVictory) return true;

        // The menu patch suppresses SwitchToMenu on the server.
        if (!betrayed) quest.OnQuestFailedWithDefeat();
        else if (state == BattleState.AttackerVictory) quest.OnBattleWonWithBetrayal();
        else quest.OnBattleLostWithBetrayal();
        return true;
    }

    internal static Branch BranchFor(BattleState result, bool betrayed) => (result, betrayed) switch
    {
        (BattleState.None, false) => Branch.LoyalRetreat,
        (BattleState.None, true) => Branch.BetrayalRetreat,
        (BattleState.AttackerVictory, false) => Branch.LoyalVictory,
        (BattleState.AttackerVictory, true) => Branch.BetrayalVictory,
        (_, false) => Branch.LoyalDefeat,
        (_, true) => Branch.BetrayalDefeat,
    };

    private static (BattleState State, bool Betrayed)? FightResult(Branch branch) => branch switch
    {
        Branch.LoyalVictory => (BattleState.AttackerVictory, false),
        Branch.LoyalDefeat => (BattleState.DefenderVictory, false),
        Branch.LoyalRetreat => (BattleState.None, false),
        Branch.BetrayalVictory => (BattleState.AttackerVictory, true),
        Branch.BetrayalDefeat => (BattleState.DefenderVictory, true),
        Branch.BetrayalRetreat => (BattleState.None, true),
        _ => null
    };

    private static void PayOwner(Quest quest)
    {
        quest._onQuestSucceededLog = quest.AddLog(quest.OnQuestSucceededLogText);
        GainRenownAction.Apply(Hero.MainHero, Quest.RenownChangeOnSuccess);
        GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, quest._rewardGold);
        TraitLevelingHelper.OnIssueSolvedThroughQuest(quest.QuestGiver, new[] { Tuple.Create(DefaultTraits.Honor, 50) });
        quest.QuestGiver.AddPower(Quest.QuestGiverNotablePowerChangeOnSuccess);
        quest._rivalGangLeader.AddPower(Quest.RivalGangLeaderPowerChangeOnSuccess);
        quest.RelationshipChangeWithQuestGiver = Quest.QuestGiverRelationChangeOnSuccess;
        ChangeRelationAction.ApplyPlayerRelation(quest._rivalGangLeader, Quest.RivalGangLeaderRelationChangeOnSuccess);
        quest.CompleteQuestWithSuccess();
    }
}
