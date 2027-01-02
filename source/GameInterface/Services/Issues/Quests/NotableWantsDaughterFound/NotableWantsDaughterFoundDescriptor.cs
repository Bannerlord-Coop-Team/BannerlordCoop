using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Registers both solutions for the village search.</summary>
internal sealed class NotableWantsDaughterFoundDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public NotableWantsDaughterFoundDescriptor(
        NotableWantsDaughterFoundCreationCaptureStrategy creation,
        NotableWantsDaughterFoundQuestSolutionAcceptStrategy quest,
        NotableWantsDaughterFoundAlternativeSolutionAcceptStrategy alternative,
        NotableWantsDaughterFoundFinalizationProofStrategy proof)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = quest;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = proof;
    }
}
