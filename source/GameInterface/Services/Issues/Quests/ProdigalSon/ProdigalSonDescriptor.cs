using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;

namespace GameInterface.Services.Issues.Quests.ProdigalSon;

/// <summary>Registers both the personal rescue and the companion solution.</summary>
internal sealed class ProdigalSonDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public ProdigalSonDescriptor(
        ProdigalSonCreationCaptureStrategy creation,
        ProdigalSonQuestSolutionAcceptStrategy quest,
        ProdigalSonAlternativeSolutionAcceptStrategy alternative,
        ProdigalSonFinalizationProofStrategy proof)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = quest;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = proof;
    }
}
