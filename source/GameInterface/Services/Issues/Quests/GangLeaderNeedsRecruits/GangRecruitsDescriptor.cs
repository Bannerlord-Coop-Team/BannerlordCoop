using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssue;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>Registers the gang leader's recruits quest with the co-op quest framework.</summary>
internal class GangRecruitsDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public GangRecruitsDescriptor(
        GangRecruitsCreationCaptureStrategy creationCaptureStrategy,
        GangRecruitsQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
        GangRecruitsAlternativeSolutionAcceptStrategy alternativeSolutionAcceptStrategy,
        GangRecruitsFinalizationProofStrategy finalizationProofStrategy)
    {
        CreationCaptureStrategy = creationCaptureStrategy;
        QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
        AlternativeSolutionAcceptStrategy = alternativeSolutionAcceptStrategy;
        FinalizationProofStrategy = finalizationProofStrategy;
    }
}
