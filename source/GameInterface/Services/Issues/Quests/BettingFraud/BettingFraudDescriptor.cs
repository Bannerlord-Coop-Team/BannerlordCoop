using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudIssue;

namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>Registers Betting Fraud, a gang leader's deal to fix five tournaments.</summary>
internal class BettingFraudDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy => null;
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public BettingFraudDescriptor(
        BettingFraudCreationCaptureStrategy creationCaptureStrategy,
        BettingFraudQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
        BettingFraudFinalizationProofStrategy finalizationProofStrategy)
    {
        CreationCaptureStrategy = creationCaptureStrategy;
        QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
        FinalizationProofStrategy = finalizationProofStrategy;
    }
}
