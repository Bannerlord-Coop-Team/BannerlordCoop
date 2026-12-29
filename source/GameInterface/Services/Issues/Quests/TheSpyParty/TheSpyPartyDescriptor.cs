using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>Registers the lord's investigation and the companion solution.</summary>
internal sealed class TheSpyPartyDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public TheSpyPartyDescriptor(TheSpyPartyCreationCaptureStrategy creation,
        TheSpyPartyQuestSolutionAcceptStrategy accept,
        TheSpyPartyAlternativeSolutionAcceptStrategy alternative,
        TheSpyPartyFinalizationProofStrategy finalization)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = accept;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = finalization;
    }
}
