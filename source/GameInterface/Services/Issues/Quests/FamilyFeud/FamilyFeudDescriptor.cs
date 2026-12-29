using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Registers Family Feud for personal, companion and lord solutions.</summary>
internal sealed class FamilyFeudDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public FamilyFeudDescriptor(FamilyFeudCreationCaptureStrategy creation, FamilyFeudQuestSolutionAcceptStrategy quest,
        FamilyFeudAlternativeSolutionAcceptStrategy alternative, FamilyFeudFinalizationProofStrategy proof)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = quest;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = proof;
    }
}
