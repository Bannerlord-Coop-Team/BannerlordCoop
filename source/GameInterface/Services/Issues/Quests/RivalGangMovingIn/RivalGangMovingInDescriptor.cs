using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Enables the gang fight and the companion solution.</summary>
internal sealed class RivalGangMovingInDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public RivalGangMovingInDescriptor(
        RivalGangMovingInCreationCaptureStrategy creation,
        RivalGangMovingInQuestSolutionAcceptStrategy accept,
        RivalGangMovingInAlternativeSolutionAcceptStrategy alternative,
        RivalGangMovingInFinalizationProofStrategy finalization)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = accept;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = finalization;
    }
}
