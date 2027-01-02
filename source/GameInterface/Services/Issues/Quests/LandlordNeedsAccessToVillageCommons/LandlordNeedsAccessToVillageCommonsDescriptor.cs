using GameInterface.Services.Issues.Framework.Interface;
using System;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Registers the pasture escort and its companion solution.</summary>
internal class LandlordNeedsAccessToVillageCommonsDescriptor : IQuestTypeDescriptor
{
    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public LandlordNeedsAccessToVillageCommonsDescriptor(LandlordNeedsAccessToVillageCommonsCreationCaptureStrategy creation,
        LandlordNeedsAccessToVillageCommonsQuestSolutionAcceptStrategy accept,
        LandlordNeedsAccessToVillageCommonsAlternativeSolutionAcceptStrategy alternative,
        LandlordNeedsAccessToVillageCommonsFinalizationProofStrategy finalization)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = accept;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = finalization;
    }
}
