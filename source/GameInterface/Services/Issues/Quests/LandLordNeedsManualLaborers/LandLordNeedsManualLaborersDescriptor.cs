using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssue;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers;

/// <summary>Enables the landowner's manual laborers quest through the shared ownership framework.</summary>
internal class LandLordNeedsManualLaborersDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public LandLordNeedsManualLaborersDescriptor(
        LandLordNeedsManualLaborersCreationCaptureStrategy creation,
        LandLordNeedsManualLaborersQuestSolutionAcceptStrategy accept,
        LandLordNeedsManualLaborersAlternativeSolutionAcceptStrategy alternative,
        LandLordNeedsManualLaborersFinalizationProofStrategy finalization)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = accept;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = finalization;
    }
}
