using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.RuralNotableInnAndOutIssueBehavior.RuralNotableInnAndOutIssue;

namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// Registers Inn and Out, which lets vanilla offer the issue and the server sync it.
/// </summary>
internal class RuralNotableInnAndOutDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public RuralNotableInnAndOutDescriptor(
        RuralNotableInnAndOutCreationCaptureStrategy creationCaptureStrategy,
        RuralNotableInnAndOutQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
        RuralNotableInnAndOutAlternativeSolutionAcceptStrategy alternativeSolutionAcceptStrategy,
        RuralNotableInnAndOutFinalizationProofStrategy finalizationProofStrategy)
    {
        CreationCaptureStrategy = creationCaptureStrategy;
        QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
        AlternativeSolutionAcceptStrategy = alternativeSolutionAcceptStrategy;
        FinalizationProofStrategy = finalizationProofStrategy;
    }
}
