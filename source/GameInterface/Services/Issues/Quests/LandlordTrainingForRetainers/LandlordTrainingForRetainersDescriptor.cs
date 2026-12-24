using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssue;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

/// <summary>
/// Registers Train Troops for a Landlord, which lets vanilla offer the issue and the server sync it.
/// </summary>
internal class LandlordTrainingForRetainersDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public LandlordTrainingForRetainersDescriptor(
        LandlordTrainingForRetainersCreationCaptureStrategy creationCaptureStrategy,
        LandlordTrainingForRetainersQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
        LandlordTrainingForRetainersAlternativeSolutionAcceptStrategy alternativeSolutionAcceptStrategy,
        LandlordTrainingForRetainersFinalizationProofStrategy finalizationProofStrategy)
    {
        CreationCaptureStrategy = creationCaptureStrategy;
        QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
        AlternativeSolutionAcceptStrategy = alternativeSolutionAcceptStrategy;
        FinalizationProofStrategy = finalizationProofStrategy;
    }
}
