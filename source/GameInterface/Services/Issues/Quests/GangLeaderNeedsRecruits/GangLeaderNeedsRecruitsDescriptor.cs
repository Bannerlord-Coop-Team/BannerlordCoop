using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssue;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>Registers the gang leader's recruits quest with the co-op quest framework.</summary>
internal class GangLeaderNeedsRecruitsDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public GangLeaderNeedsRecruitsDescriptor(
        GangLeaderNeedsRecruitsCreationCaptureStrategy creationCaptureStrategy,
        GangLeaderNeedsRecruitsQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
        GangLeaderNeedsRecruitsAlternativeSolutionAcceptStrategy alternativeSolutionAcceptStrategy,
        GangLeaderNeedsRecruitsFinalizationProofStrategy finalizationProofStrategy)
    {
        CreationCaptureStrategy = creationCaptureStrategy;
        QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
        AlternativeSolutionAcceptStrategy = alternativeSolutionAcceptStrategy;
        FinalizationProofStrategy = finalizationProofStrategy;
    }
}
