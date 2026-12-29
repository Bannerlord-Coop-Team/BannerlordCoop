using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Registers the merchant escort and the companion alternative.</summary>
internal class SnareTheWealthyDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public SnareTheWealthyDescriptor(SnareTheWealthyCreationCaptureStrategy creation,
        SnareTheWealthyQuestSolutionAcceptStrategy accept, SnareTheWealthyAlternativeSolutionAcceptStrategy alternative,
        SnareTheWealthyFinalizationProofStrategy finalization)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = accept;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = finalization;
    }
}
