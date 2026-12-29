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
                var result = FightResult(branch);
                if (!result.HasValue) return false;
                var (state, betrayed) = result.Value;
                if (!battles.Finish(gang, state, betrayed))
                {
                    Logger.Warning("Skipped {branch} without an active gang fight for {quest}", branch, gang.StringId);
                    break;
                }
                var won = state == BattleState.AttackerVictory;
                if (betrayed) Betray(gang, won);
                else if (!won)
                {
                    gang.RelationshipChangeWithQuestGiver = -5;
                    gang.AddLog(gang.OnQuestFailedWithDefeatLogText);
                    gang.ApplyQuestFailConsequences();
                    gang.CompleteQuestWithFail();
                }
                break;
        }

        return true;
    }

    internal static (BattleState State, bool Betrayed)? FightResult(Branch branch) => branch switch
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
        GainRenownAction.Apply(Hero.MainHero, 1f);
        GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, quest._rewardGold);
        TraitLevelingHelper.OnIssueSolvedThroughQuest(quest.QuestGiver, new[] { Tuple.Create(DefaultTraits.Honor, 50) });
        quest.QuestGiver.AddPower(10f);
        quest._rivalGangLeader.AddPower(-10f);
        quest.RelationshipChangeWithQuestGiver = 5;
        ChangeRelationAction.ApplyPlayerRelation(quest._rivalGangLeader, -5);
        quest.CompleteQuestWithSuccess();
    }

    private static void Betray(Quest quest, bool won)
    {
        quest.AddLog(quest.OnQuestFailedWithBetrayalLogText);
        quest.RelationshipChangeWithQuestGiver = won ? -15 : -10;
        if (!quest._rivalGangLeader.IsDead)
            ChangeRelationAction.ApplyPlayerRelation(quest._rivalGangLeader, won ? 5 : -5);
        if (won) GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, quest._rewardGold * 2);
        TraitLevelingHelper.OnIssueSolvedThroughBetrayal(quest.QuestGiver, new[] { Tuple.Create(DefaultTraits.Honor, -100) });
        quest._rivalGangLeader.AddPower(won ? 10f : -10f);
        quest.ApplyQuestFailConsequences();
        quest.CompleteQuestWithBetrayal();
    }
}
